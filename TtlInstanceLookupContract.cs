using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Security.Cryptography;
using System.Text;
using HarmonyLib;
using UnityEngine;

namespace BlastedSwimmingTarredBugFix;

internal static class TtlInstanceLookupContract
{
    private static readonly Dictionary<string, string> Expected = new()
    {
        // Relevant original 1.0.21 method bodies only, not an assembly identity gate.
        { "UnityEngine.Component::get_transform():UnityEngine.Transform:instance", "C010DCFE33B212DA0137CEB65A8B6807C37C32837EFF7292E0A4B66488A68BBE" },
        { "UnityEngine.Object::CompareBaseObjects(UnityEngine.Object,UnityEngine.Object):System.Boolean:static", "F93CDB5B6AB63544B7CD97C7D46F1419659E93ED76FECF581E8E3D38F8C7303F" },
        { "UnityEngine.Object::GetCachedPtr():System.IntPtr:instance", "00E5DBAC39904A7E49E69339018C100343F71846FCE74FE27E4856AE15594C83" },
        { "UnityEngine.Object::IsNativeObjectAlive(UnityEngine.Object):System.Boolean:static", "216ED76BCC39FE0A3C2AB9213F9E7B27D5CF53D11B21AF8BA76DA1CDBDE1BE46" },
        { "UnityEngine.Object::op_Implicit(UnityEngine.Object):System.Boolean:static", "DF6EBBA48472D38511ECC042E01E18DD09B52AEED2AB272690A1A54525884B62" },
        { "UnityEngine.Transform::get_position():UnityEngine.Vector3:instance", "73DAD2DF53109E61C578C69EAFCA885D38F04C2EB2A7C74EC54C992BDC6C3773" },
        { "Utils::FloorToInt(System.Single):System.Int32:static", "8AFAA2B3301D5179E0919707F2718C5E9445B2050670B1205B949FACE3B5E564" },
        { "Vector2s::.ctor(System.Int32,System.Int32):void:instance", "99CACD678AFBC6F4C09C441BED77F3B6322467B80BC6A9A084610C23F6D4F56D" },
        { "Vector2s::Equals(Vector2s):System.Boolean:instance", "4698AE0BBE64C80B9229421E02A20D3DA0685C17208CC4D7941B393D36CF382B" },
        { "Vector2s::GetHashCode():System.Int32:instance", "855F0D7F75E7378F2F9E373921BCE6D2BA1942D724F1DD6781DC4145E318566D" },
        { "Vector2s::op_Equality(Vector2s,Vector2s):System.Boolean:static", "C35017CCBCDE9C5BA334BD71B6DA6738DB056527BE62DF170C50EC35F66DE912" },
        { "Vector2s::op_Inequality(Vector2s,Vector2s):System.Boolean:static", "8FA53CB1B94502D41DA257832D09B24F374D3F3FABC30C28CA41E93C9A53F141" },
        { "ZDOID::get_ID():System.UInt32:instance", "9C836537D688B184112D7156C1F4BB5D1D8576E69E4F499BAA724B1C94569612" },
        { "ZDOID::get_UserKey():System.UInt16:instance", "735414B481A936DDD5DCB51452D34F4F819CA03E7545F3431E82878BD3454D13" },
        { "ZDOID::op_Inequality(ZDOID,ZDOID):System.Boolean:static", "1EDB9511C4F79F39D2E93F3B05AB0E34E236F8D55DF99B39C1587829AC0028EF" },
        { "ZNetScene::HaveInstanceInSector(Vector2s):System.Boolean:instance", "98C7F68DBD3829619AEFA393959C096A2C9AC8B8D66E3F75628240282FAAB9BC" },
        { "ZNetScene::get_instance():ZNetScene:static", "A2F67673AF4E28987ACF3E29BE6AD2C4CF3A32E463E84BEBBF54E46761F7AF1A" },
        { "ZoneSystem::GetZone(UnityEngine.Vector3):Vector2s:static", "CE524EA98DD7B4B219F49F8CB813B916F6B7E619664D6F4B1FEAA055DCCD7D3D" },
        { "ZoneSystem::UpdateTTL(System.Single):System.Void:instance", "383EB38087A80D7348BF1C981590006BA6E9147327EB967C9484B3CCD54079C7" },
    };

    internal static MethodBase[] Resolve()
    {
        var roots = new List<MethodBase>
        {
            AccessTools.DeclaredMethod(typeof(ZoneSystem), "UpdateTTL", new[] { typeof(float) }),
            AccessTools.DeclaredMethod(typeof(ZNetScene), "HaveInstanceInSector", new[] { typeof(Vector2s) }),
            AccessTools.DeclaredMethod(typeof(Vector2s), "Equals", new[] { typeof(Vector2s) }),
            AccessTools.DeclaredMethod(typeof(Vector2s), "GetHashCode"),
            AccessTools.DeclaredMethod(typeof(Vector2s), "op_Inequality", new[] { typeof(Vector2s), typeof(Vector2s) }),
            AccessTools.DeclaredMethod(typeof(ZDOID), "op_Inequality", new[] { typeof(ZDOID), typeof(ZDOID) }),
        };
        var allowed = new HashSet<Type> { typeof(Vector2s), typeof(ZDOID), typeof(Utils), typeof(UnityEngine.Object),
            typeof(Component), typeof(Transform) };
        var all = new HashSet<MethodBase>();
        for (int i = 0; i < roots.Count; i++)
        {
            MethodBase method = roots[i] ?? throw new InvalidOperationException("TTL dependency unavailable.");
            if (!all.Add(method) || method.GetMethodBody() == null) continue;
            foreach (CodeInstruction instruction in PatchProcessor.GetOriginalInstructions(method))
                if (instruction.operand is MethodBase called && !(called.DeclaringType == typeof(UnityEngine.Object) && called.Name.StartsWith("Destroy", StringComparison.Ordinal)) &&
                    (allowed.Contains(called.DeclaringType!) ||
                     called.DeclaringType == typeof(ZNetScene) && called.Name == "get_instance" ||
                     called.DeclaringType == typeof(ZoneSystem) && called.Name == "GetZone"))
                    roots.Add(called);
        }
        return all.OrderBy(Signature, StringComparer.Ordinal).ToArray();
    }

    internal static MethodBase[] Validate()
    {
        FieldInfo instances = AccessTools.DeclaredField(typeof(ZNetScene), "m_instances");
        if (instances?.FieldType != typeof(Dictionary<ZDO, ZNetView>) || !instances.IsPrivate || instances.IsStatic)
            throw new InvalidOperationException("Scene registry field changed.");
        MethodBase[] methods = Resolve();
        foreach (MethodBase method in methods)
        {
            if (method.GetMethodBody() == null) continue; // Native getters keep original invocation.
            if (!Expected.TryGetValue(Signature(method), out string? expected) || Fingerprint(method, PatchProcessor.GetOriginalInstructions(method)) != expected)
                throw new InvalidOperationException("Unknown TTL dependency: " + Signature(method));
        }
        return methods;
    }

    internal static void ValidateTtl(IEnumerable<CodeInstruction> instructions)
    {
        MethodInfo ttl = AccessTools.DeclaredMethod(typeof(ZoneSystem), "UpdateTTL", new[] { typeof(float) });
        var codes = instructions.ToList();
        if (!Expected.TryGetValue(Signature(ttl), out string? expected) || Fingerprint(ttl, codes) != expected)
            throw new InvalidOperationException("Original synchronous TTL loop changed.");
        MethodInfo query = AccessTools.DeclaredMethod(typeof(ZNetScene), "HaveInstanceInSector", new[] { typeof(Vector2s) });
        if (codes.Count(code => code.Calls(query)) != 1)
            throw new InvalidOperationException("TTL occupancy query call is not unique.");
    }

    // Canonical relevant IL: no tokens, MVID, assembly version, byte branch offsets
    // or nops. Branches use instruction ordinals; locals and exception blocks remain.
    internal static string Fingerprint(MethodBase method, IEnumerable<CodeInstruction> instructions)
    {
        List<CodeInstruction> codes = instructions.ToList();
        var labels = new Dictionary<Label, int>();
        int ordinal = 0;
        foreach (CodeInstruction code in codes)
        {
            foreach (Label label in code.labels) labels[label] = ordinal;
            if (code.opcode != OpCodes.Nop) ordinal++;
        }
        var text = new StringBuilder(Signature(method)).Append('\n');
        foreach (LocalVariableInfo local in method.GetMethodBody()!.LocalVariables)
            text.Append("local:").Append(TypeName(local.LocalType)).Append(':').Append(local.IsPinned).Append('\n');
        foreach (CodeInstruction code in codes)
        {
            foreach (ExceptionBlock block in code.blocks)
                text.Append("block:").Append(block.blockType).Append(':').Append(TypeName(block.catchType)).Append('\n');
            if (code.opcode == OpCodes.Nop) continue;
            string op = code.opcode.Name!;
            object? operand = code.operand;
            if (operand is Label || operand is Label[])
                op = op.EndsWith(".s", StringComparison.Ordinal) ? op.Substring(0, op.Length - 2) : op;
            if (op.StartsWith("ldc.i4.", StringComparison.Ordinal) && op != "ldc.i4.s")
            { operand = op == "ldc.i4.m1" ? -1 : int.Parse(op.Substring(7), CultureInfo.InvariantCulture); op = "ldc.i4"; }
            else if (op == "ldc.i4.s") op = "ldc.i4";
            foreach (string localOp in new[] { "ldarg", "ldarga", "starg", "ldloc", "ldloca", "stloc" })
            {
                if (!op.StartsWith(localOp + ".", StringComparison.Ordinal)) continue;
                string suffix = op.Substring(localOp.Length + 1);
                if (suffix != "s") operand = int.Parse(suffix, CultureInfo.InvariantCulture);
                op = localOp; break;
            }
            text.Append(op).Append(':');
            if (operand is Label label) text.Append(labels[label]);
            else if (operand is Label[] targets) text.Append(string.Join(",", targets.Select(target => labels[target])));
            else if (operand is MemberInfo member) text.Append(Signature(member));
            else if (operand is LocalVariableInfo local) text.Append(local.LocalIndex);
            else if (operand is ParameterInfo parameter) text.Append(parameter.Position + (method.IsStatic ? 0 : 1));
            else if (operand is string value) text.Append(Convert.ToBase64String(Encoding.UTF8.GetBytes(value)));
            else if (operand != null) text.Append(Convert.ToString(operand, CultureInfo.InvariantCulture));
            text.Append('\n');
        }
        using SHA256 hash = SHA256.Create();
        return BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(text.ToString()))).Replace("-", "");
    }

    internal static string Signature(MemberInfo member)
    {
        if (member is Type type) return TypeName(type);
        if (member is FieldInfo field) return TypeName(field.DeclaringType) + "::" + field.Name + ":" + TypeName(field.FieldType);
        if (member is MethodBase method) return TypeName(method.DeclaringType) + "::" + method.Name + "(" +
            string.Join(",", method.GetParameters().Select(parameter => TypeName(parameter.ParameterType))) + "):" +
            (method is MethodInfo info ? TypeName(info.ReturnType) : "void") + (method.IsStatic ? ":static" : ":instance");
        throw new InvalidOperationException("Unsupported TTL metadata operand: " + member);
    }

    private static string TypeName(Type? type)
    {
        if (type == null) return "";
        if (type.IsByRef) return TypeName(type.GetElementType()) + "&";
        if (type.IsPointer) return TypeName(type.GetElementType()) + "*";
        if (type.IsArray) return TypeName(type.GetElementType()) + "[" + new string(',', type.GetArrayRank() - 1) + "]";
        if (type.IsGenericParameter) return "!" + type.GenericParameterPosition;
        if (type.IsGenericType) return type.GetGenericTypeDefinition().FullName + "<" + string.Join(",", type.GetGenericArguments().Select(TypeName)) + ">";
        return type.FullName!;
    }
}
