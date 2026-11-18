using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using HarmonyLib;
using UnityEngine;

namespace BlastedSwimmingTarredBugFix;

/// <summary>
/// Small, independent optimizations of the original game paths, applied automatically
/// after their contract checks. No save, ownership, or simulation budget changes.
/// </summary>
internal static class RuntimeOptimizations
{
    private static readonly List<(MethodBase Original, MethodInfo Patch)> Installed = new();
    private static bool _running;
    internal static bool Running => _running;

    internal static void Install(Harmony harmony)
    {
        if (_running)
            return;

        _running = true;
        InstallFeature(harmony, "Chebyshev distance allocation", () =>
        {
            MethodInfo target = Required(typeof(Utils), "ChebyshevDistance", typeof(Vector3), typeof(Vector3));
            Patch(harmony, target, typeof(Distance), nameof(Distance.Transpile), HarmonyPatchType.Transpiler);
        });
        InstallFeature(harmony, "Hotbar key allocation", () =>
        {
            Patch(harmony, Required(typeof(Player), "Update"), typeof(Hotbar), nameof(Hotbar.Transpile), HarmonyPatchType.Transpiler);
        });
        InstallFeature(harmony, "Collision contact allocation", () =>
        {
            Patch(harmony, Required(typeof(Character), "OnCollisionStay", typeof(Collision)), typeof(Contacts),
                nameof(Contacts.CharacterTranspile), HarmonyPatchType.Transpiler);
            Patch(harmony, Required(typeof(ImpactEffect), "OnCollisionEnter", typeof(Collision)), typeof(Contacts),
                nameof(Contacts.DirectTranspile), HarmonyPatchType.Transpiler);
            Patch(harmony, Required(typeof(FloatingTerrain), "OnCollisionStay", typeof(Collision)), typeof(Contacts),
                nameof(Contacts.DirectTranspile), HarmonyPatchType.Transpiler);
        });
        InstallFeature(harmony, "Completed material fades", () =>
        {
            MethodInfo update = Required(typeof(MaterialFader), "Update");
            Fades.Prepare(update);
            Patch(harmony, update, typeof(Fades), nameof(Fades.Prefix), HarmonyPatchType.Prefix);
            Patch(harmony, update, typeof(Fades), nameof(Fades.Postfix), HarmonyPatchType.Postfix);
            Patch(harmony, Required(typeof(ZNetScene), "Shutdown"), typeof(Fades), nameof(Fades.SceneShutdownPrefix), HarmonyPatchType.Prefix);
        });
        InstallFeature(harmony, "Cooking station slot keys", () =>
        {
            Type status = typeof(CookingStation).GetNestedType("Status", BindingFlags.NonPublic | BindingFlags.Public)
                ?? throw new MissingMemberException("CookingStation.Status");
            Require(status.IsEnum && Enum.GetUnderlyingType(status) == typeof(int), "CookingStation.Status is no longer an Int32 enum.");
            Patch(harmony, Required(typeof(CookingStation), "GetSlot", typeof(int), typeof(string).MakeByRefType(),
                typeof(float).MakeByRefType(), status.MakeByRefType(), typeof(bool).MakeByRefType()),
                typeof(CookingSlotKeys), nameof(CookingSlotKeys.Transpile), HarmonyPatchType.Transpiler);
            Patch(harmony, Required(typeof(CookingStation), "SetSlot", typeof(int), typeof(string), typeof(float),
                status, typeof(bool), typeof(long)),
                typeof(CookingSlotKeys), nameof(CookingSlotKeys.Transpile), HarmonyPatchType.Transpiler);
        });
        InstallFeature(harmony, "Looping sound registration", () =>
        {
            MethodInfo target = Required(typeof(AudioMan), "RegisterLoopingSound", typeof(ZSFX));
            LoopingSoundRegistration.Prepare(target);
            Patch(harmony, target, typeof(LoopingSoundRegistration), nameof(LoopingSoundRegistration.Prefix), HarmonyPatchType.Prefix);
        });
    }

    /// <summary>Call on the main thread before removing this module's Harmony patches.</summary>
    internal static void Stop()
    {
        _running = false;
        Fades.Clear();
        Installed.Clear();
    }

    private static void InstallFeature(Harmony harmony, string name, Action install)
    {
        int first = Installed.Count;
        try
        {
            install();
            LiquidStuckFixPlugin.Log.LogInfo("Installed runtime optimization: " + name + ".");
        }
        catch (Exception exception)
        {
            for (int i = Installed.Count - 1; i >= first; i--)
            {
                var hook = Installed[i];
                try
                {
                    harmony.Unpatch(hook.Original, hook.Patch);
                    Installed.RemoveAt(i);
                }
                catch (Exception cleanup)
                {
                    LiquidStuckFixPlugin.Log.LogError($"Could not roll back {name}: {cleanup.Message}");
                }
            }
            LiquidStuckFixPlugin.Log.LogWarning($"Runtime optimization skipped ({name}): {exception.Message}");
        }
    }

    private static MethodInfo Required(Type type, string name, params Type[] arguments) =>
        AccessTools.DeclaredMethod(type, name, arguments) ??
        throw new MissingMethodException(type.FullName, name);

    private static void Patch(Harmony harmony, MethodBase original, Type type, string name, HarmonyPatchType kind)
    {
        MethodInfo patch = AccessTools.DeclaredMethod(type, name) ?? throw new MissingMethodException(type.FullName, name);
        // Record before Patch: rollback also covers a backend that fails after registration.
        Installed.Add((original, patch));
        HarmonyMethod method = new(patch) { priority = Priority.Last };
        switch (kind)
        {
            case HarmonyPatchType.Prefix: harmony.Patch(original, prefix: method); break;
            case HarmonyPatchType.Postfix: harmony.Patch(original, postfix: method); break;
            case HarmonyPatchType.Transpiler: harmony.Patch(original, transpiler: method); break;
            default: throw new ArgumentOutOfRangeException(nameof(kind));
        }
    }

    private static List<CodeInstruction> Copy(IEnumerable<CodeInstruction> input) =>
        input.Select(code => new CodeInstruction(code)).ToList();

    private static void Nop(CodeInstruction code)
    {
        code.opcode = OpCodes.Nop;
        code.operand = null;
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }

    internal static class Distance
    {
        private static readonly MethodInfo MaxArray = Required(typeof(Mathf), "Max", typeof(float[]));
        private static readonly MethodInfo Abs = Required(typeof(Mathf), "Abs", typeof(float));
        private static readonly MethodInfo MaxValues = Required(typeof(Distance), nameof(Max3), typeof(float), typeof(float), typeof(float));

        // Preserve Mathf.Max(float[])'s comparison order, including a first NaN
        // and signed zero. Nested two-argument Max calls do not do that.
        internal static float Max3(float first, float second, float third)
        {
            if (second > first) first = second;
            if (third > first) first = third;
            return first;
        }

        internal static IEnumerable<CodeInstruction> Transpile(IEnumerable<CodeInstruction> instructions)
        {
            List<CodeInstruction> original = instructions.ToList();
            Require(TryRewrite(original, out List<CodeInstruction> result),
                "Utils.ChebyshevDistance no longer has the expected three-value array expression.");
            return result;
        }

        internal static bool TryRewrite(IReadOnlyList<CodeInstruction> original, out List<CodeInstruction> result)
        {
            List<CodeInstruction> rewritten = Copy(original);
            result = rewritten;
            // There are no branches or locals in the supported expression. Match
            // the whole allocation scaffold rather than counting unrelated stores.
            int[] significant = Enumerable.Range(0, rewritten.Count).Where(i => rewritten[i].opcode != OpCodes.Nop).ToArray();
            int cursor = 0;
            bool Take(Func<CodeInstruction, bool> predicate, bool erase = false)
            {
                if (cursor >= significant.Length || !predicate(rewritten[significant[cursor]])) return false;
                if (erase) Nop(rewritten[significant[cursor]]);
                cursor++;
                return true;
            }
            if (!Take(c => c.LoadsConstant(3L), true) || !Take(c => c.opcode == OpCodes.Newarr && Equals(c.operand, typeof(float)), true))
                return false;
            string[] axes = { "x", "y", "z" };
            for (int axis = 0; axis < 3; axis++)
            {
                int index = axis;
                FieldInfo? field = AccessTools.Field(typeof(Vector3), axes[axis]);
                if (!Take(c => c.opcode == OpCodes.Dup, true) || !Take(c => c.LoadsConstant(index), true) ||
                    !Take(c => c.opcode == OpCodes.Ldarg_0) || !Take(c => c.LoadsField(field)) ||
                    !Take(c => c.opcode == OpCodes.Ldarg_1) || !Take(c => c.LoadsField(field)) ||
                    !Take(c => c.opcode == OpCodes.Sub) || !Take(c => c.Calls(Abs)) ||
                    !Take(c => c.opcode == OpCodes.Stelem_R4, true))
                    return false;
            }
            if (cursor >= significant.Length || !result[significant[cursor]].Calls(MaxArray)) return false;
            result[significant[cursor]].opcode = OpCodes.Call;
            result[significant[cursor++]].operand = MaxValues;
            return Take(c => c.opcode == OpCodes.Ret) && cursor == significant.Length;
        }
    }

    internal static class Hotbar
    {
        private static readonly MethodInfo Format = Required(typeof(string), nameof(string.Format), typeof(string), typeof(object));
        private static readonly MethodInfo Key = Required(typeof(Hotbar), nameof(KeyName), typeof(int));
        private static readonly MethodInfo AltKey = Required(typeof(Hotbar), nameof(AltKeyName), typeof(int));
        private static string[] _keys = Array.Empty<string>();
        private static string[] _altKeys = Array.Empty<string>();
        private static NumberFormatInfo? _format;

        internal static string KeyName(int slot) => Name(slot, false);
        internal static string AltKeyName(int slot) => Name(slot, true);

        private static string Name(int slot, bool alternate)
        {
            // Keep formatting semantics when a language/culture change replaces
            // the current number format. Unusual slots keep the original path.
            NumberFormatInfo current = CultureInfo.CurrentCulture.NumberFormat;
            if (!ReferenceEquals(_format, current))
            {
                _format = current;
                _keys = new string[16];
                _altKeys = new string[16];
                for (int i = 0; i < 16; i++)
                {
                    _keys[i] = string.Format("Hotbar{0}", i);
                    _altKeys[i] = string.Format("Hotbar{0}Alt", i);
                }
            }
            return (uint)slot < 16u ? (alternate ? _altKeys[slot] : _keys[slot]) :
                string.Format(alternate ? "Hotbar{0}Alt" : "Hotbar{0}", slot);
        }

        internal static IEnumerable<CodeInstruction> Transpile(IEnumerable<CodeInstruction> instructions)
        {
            List<CodeInstruction> original = instructions.ToList();
            Require(TryRewrite(original, out List<CodeInstruction> result),
                "Player.Update no longer has exactly the two supported hotbar key formats.");
            return result;
        }

        internal static bool TryRewrite(IReadOnlyList<CodeInstruction> original, out List<CodeInstruction> result)
        {
            result = Copy(original);
            int normal = 0, alternate = 0;
            for (int i = 0; i < result.Count; i++)
            {
                if (result[i].opcode != OpCodes.Ldstr || result[i].operand is not string format ||
                    (format != "Hotbar{0}" && format != "Hotbar{0}Alt")) continue;
                if (i + 3 >= result.Count || !result[i + 1].IsLdloc() || result[i + 2].opcode != OpCodes.Box ||
                    !Equals(result[i + 2].operand, typeof(int)) || !result[i + 3].Calls(Format) ||
                    result[i + 1].labels.Count != 0 || result[i + 2].labels.Count != 0 || result[i + 3].labels.Count != 0)
                    return false;
                bool alt = format == "Hotbar{0}Alt";
                if (alt) alternate++; else normal++;
                Nop(result[i]);
                Nop(result[i + 2]);
                result[i + 3].opcode = OpCodes.Call;
                result[i + 3].operand = alt ? AltKey : Key;
                i += 3;
            }
            return normal == 1 && alternate == 1;
        }
    }

    internal static class Contacts
    {
        private static readonly MethodInfo ArrayGetter = AccessTools.PropertyGetter(typeof(Collision), nameof(Collision.contacts));
        private static readonly MethodInfo CountGetter = AccessTools.PropertyGetter(typeof(Collision), nameof(Collision.contactCount));
        private static readonly MethodInfo ContactGetter = Required(typeof(Contacts), nameof(ContactAt), typeof(Collision), typeof(int));
        private static readonly MethodInfo NormalGetter = AccessTools.PropertyGetter(typeof(ContactPoint), nameof(ContactPoint.normal));
        private static readonly MethodInfo NormalAtMethod = Required(typeof(Contacts), nameof(NormalAt), typeof(Collision), typeof(int));

        internal static ContactPoint ContactAt(Collision collision, int index)
        {
            // Keep the original array-index failure for zero/invalid contacts.
            if ((uint)index >= (uint)collision.contactCount) throw new IndexOutOfRangeException();
            return collision.GetContact(index);
        }

        private static Vector3 NormalAt(Collision collision, int index) => ContactAt(collision, index).normal;

        internal static IEnumerable<CodeInstruction> DirectTranspile(IEnumerable<CodeInstruction> instructions, MethodBase __originalMethod)
        {
            List<CodeInstruction> original = instructions.ToList();
            bool impact = __originalMethod.DeclaringType == typeof(ImpactEffect);
            Require(TryRewriteDirect(original, impact, out List<CodeInstruction> result),
                __originalMethod.DeclaringType?.Name + "." + __originalMethod.Name + " has an unexpected contact-array use.");
            return result;
        }

        internal static bool TryRewriteDirect(IReadOnlyList<CodeInstruction> original, bool impact, out List<CodeInstruction> result)
        {
            result = Copy(original);
            int lengths = 0, indexes = 0;
            for (int i = 0; i < result.Count; i++)
            {
                if (!result[i].Calls(ArrayGetter)) continue;
                if (i + 1 < result.Count && result[i + 1].opcode == OpCodes.Ldlen && result[i + 1].labels.Count == 0)
                {
                    result[i].opcode = OpCodes.Callvirt;
                    result[i].operand = CountGetter;
                    Nop(result[i + 1]);
                    lengths++;
                }
                else if (i + 2 < result.Count && result[i + 1].LoadsConstant(0L) &&
                    IsContactLoad(result[i + 2]) && result[i + 1].labels.Count == 0 && result[i + 2].labels.Count == 0)
                {
                    Nop(result[i]);
                    result[i + 2].opcode = OpCodes.Call;
                    result[i + 2].operand = ContactGetter;
                    indexes++;
                }
                else if (!impact && i + 3 < result.Count && result[i + 1].LoadsConstant(0L) &&
                    result[i + 2].opcode == OpCodes.Ldelema && Equals(result[i + 2].operand, typeof(ContactPoint)) &&
                    result[i + 3].Calls(NormalGetter) && result[i + 1].labels.Count == 0 &&
                    result[i + 2].labels.Count == 0 && result[i + 3].labels.Count == 0)
                {
                    // FloatingTerrain reads contacts[0].normal through an address.
                    // Return just that value without exposing a temporary address.
                    Nop(result[i]);
                    Nop(result[i + 2]);
                    result[i + 3].opcode = OpCodes.Call;
                    result[i + 3].operand = NormalAtMethod;
                    indexes++;
                }
                else return false;
            }
            return indexes == 1 && lengths == (impact ? 1 : 0);
        }

        internal static IEnumerable<CodeInstruction> CharacterTranspile(IEnumerable<CodeInstruction> instructions, ILGenerator generator)
        {
            List<CodeInstruction> original = instructions.ToList();
            Require(TryRewriteCharacter(original, generator, out List<CodeInstruction> result),
                "Character.OnCollisionStay no longer uses its contact array only for the supported loop.");
            return result;
        }

        internal static bool TryRewriteCharacter(IReadOnlyList<CodeInstruction> original, ILGenerator generator, out List<CodeInstruction> result)
        {
            result = Copy(original);
            int getter = -1;
            for (int i = 0; i < result.Count; i++)
                if (result[i].Calls(ArrayGetter)) { if (getter >= 0) return false; getter = i; }
            if (getter < 0 || getter + 1 >= result.Count || !TryLocal(result[getter + 1], true, out int arrayLocal)) return false;
            int indexedLoad = -1, lengthLoad = -1;
            for (int i = 0; i < result.Count; i++)
            {
                if (i == getter + 1) continue;
                if (TryLocal(result[i], true, out int store) && store == arrayLocal) return false;
                if (IsLocalAddress(result[i], arrayLocal)) return false;
                if (!TryLocal(result[i], false, out int load) || load != arrayLocal) continue;
                if (i + 2 < result.Count && result[i + 1].IsLdloc() && IsContactLoad(result[i + 2]) && indexedLoad < 0)
                    indexedLoad = i;
                else if (i + 1 < result.Count && result[i + 1].opcode == OpCodes.Ldlen && lengthLoad < 0)
                    lengthLoad = i;
                else return false;
            }
            if (indexedLoad < 0 || lengthLoad < 0 || result[getter + 1].labels.Count != 0 ||
                result[indexedLoad + 1].labels.Count != 0 || result[indexedLoad + 2].labels.Count != 0 ||
                result[lengthLoad + 1].labels.Count != 0) return false;
            LocalBuilder collisionLocal = generator.DeclareLocal(typeof(Collision));
            Nop(result[getter]); // Leaves the Collision on the stack, not a shared array.
            result[getter + 1].opcode = OpCodes.Stloc;
            result[getter + 1].operand = collisionLocal;
            result[indexedLoad].opcode = OpCodes.Ldloc;
            result[indexedLoad].operand = collisionLocal;
            result[indexedLoad + 2].opcode = OpCodes.Call;
            result[indexedLoad + 2].operand = ContactGetter;
            result[lengthLoad].opcode = OpCodes.Ldloc;
            result[lengthLoad].operand = collisionLocal;
            result[lengthLoad + 1].opcode = OpCodes.Callvirt;
            result[lengthLoad + 1].operand = CountGetter;
            return true;
        }

        private static bool IsContactLoad(CodeInstruction instruction) =>
            instruction.opcode == OpCodes.Ldelem && Equals(instruction.operand, typeof(ContactPoint));

        private static bool IsLocalAddress(CodeInstruction code, int local) =>
            (code.opcode == OpCodes.Ldloca || code.opcode == OpCodes.Ldloca_S) && LocalIndex(code.operand) == local;

        private static int LocalIndex(object operand) => operand switch
        {
            LocalBuilder builder => builder.LocalIndex,
            LocalVariableInfo variable => variable.LocalIndex,
            byte value => value,
            sbyte value => value,
            short value => value,
            int value => value,
            _ => -1
        };

        private static bool TryLocal(CodeInstruction code, bool store, out int index)
        {
            index = -1;
            OpCode[] shortForms = store ? new[] { OpCodes.Stloc_0, OpCodes.Stloc_1, OpCodes.Stloc_2, OpCodes.Stloc_3 } :
                new[] { OpCodes.Ldloc_0, OpCodes.Ldloc_1, OpCodes.Ldloc_2, OpCodes.Ldloc_3 };
            for (int i = 0; i < shortForms.Length; i++)
                if (code.opcode == shortForms[i]) { index = i; return true; }
            if (code.opcode == (store ? OpCodes.Stloc : OpCodes.Ldloc) || code.opcode == (store ? OpCodes.Stloc_S : OpCodes.Ldloc_S))
                index = LocalIndex(code.operand);
            return index >= 0;
        }
    }

    internal static class Fades
    {
        private sealed class Applied
        {
            internal MaterialPropertyBlock? Block;
            internal Renderer[] Renderers = Array.Empty<Renderer>();
        }

        private static AccessTools.FieldRef<MaterialFader, bool>? _started;
        private static AccessTools.FieldRef<MaterialFader.FadeProperty, bool>? _finished;
        private static AccessTools.FieldRef<MaterialFader, MaterialPropertyBlock>? _block;
        private static ConditionalWeakTable<MaterialFader, Applied> _applied = new();

        internal static void Prepare(MethodInfo update)
        {
            _started = AccessTools.FieldRefAccess<MaterialFader, bool>("m_started");
            _finished = AccessTools.FieldRefAccess<MaterialFader.FadeProperty, bool>("m_finished");
            _block = AccessTools.FieldRefAccess<MaterialFader, MaterialPropertyBlock>("m_propertyBlock");
            List<CodeInstruction> body = PatchProcessor.GetOriginalInstructions(update);
            MethodInfo fadeUpdate = Required(typeof(MaterialFader.FadeProperty), "Update", typeof(float), typeof(MaterialPropertyBlock).MakeByRefType());
            MethodInfo setBlock = Required(typeof(Renderer), "SetPropertyBlock", typeof(MaterialPropertyBlock));
            Require(body.Count(c => c.Calls(fadeUpdate)) == 1 && body.Count(c => c.Calls(setBlock)) == 1 &&
                body.All(c => c.opcode != OpCodes.Stfld && c.opcode != OpCodes.Stsfld && c.opcode != OpCodes.Newobj) &&
                body.Where(c => c.opcode.FlowControl == FlowControl.Call).All(c => AllowedCall(c.operand as MethodInfo, fadeUpdate, setBlock)),
                "MaterialFader.Update has changed beyond the supported fade-and-apply loop.");
        }

        private static bool AllowedCall(MethodInfo? method, MethodInfo fadeUpdate, MethodInfo setBlock)
        {
            if (method == null) return false;
            if (method == fadeUpdate || method == setBlock || method == AccessTools.PropertyGetter(typeof(Time), nameof(Time.deltaTime))) return true;
            Type? type = method.DeclaringType;
            return (type == typeof(List<MaterialFader.FadeProperty>) || type == typeof(List<Renderer>) ||
                type == typeof(List<MaterialFader.FadeProperty>.Enumerator) || type == typeof(List<Renderer>.Enumerator) || type == typeof(IDisposable)) &&
                (method.Name == "GetEnumerator" || method.Name == "MoveNext" || method.Name == "get_Current" || method.Name == "Dispose");
        }

        internal static bool AllFinished(List<MaterialFader.FadeProperty>? properties)
        {
            if (_finished == null || properties == null || properties.Count == 0) return false;
            for (int i = 0; i < properties.Count; i++)
                if (properties[i] == null || !_finished(properties[i])) return false;
            return true;
        }

        internal static bool Prefix(MaterialFader __instance, bool __runOriginal)
        {
            if (!__runOriginal) return false;
            if (!_running || _started == null || _block == null || !_started(__instance) || !AllFinished(__instance.m_fadeProperties)) return true;
            if (!_applied.TryGetValue(__instance, out Applied? applied) || applied == null || !ReferenceEquals(applied.Block, _block(__instance))) return true;
            List<Renderer>? renderers = __instance.m_renderers;
            if (renderers == null || applied.Renderers.Length != renderers.Count) return true;
            for (int i = 0; i < renderers.Count; i++)
                if (!ReferenceEquals(applied.Renderers[i], renderers[i])) return true;
            return false;
        }

        internal static void Postfix(MaterialFader __instance, bool __runOriginal)
        {
            if (!_running || !__runOriginal || _started == null || _block == null || !_started(__instance) ||
                !AllFinished(__instance.m_fadeProperties) || __instance.m_renderers == null) return;
            Applied applied = _applied.GetOrCreateValue(__instance);
            applied.Block = _block(__instance);
            List<Renderer> renderers = __instance.m_renderers;
            if (applied.Renderers.Length != renderers.Count) applied.Renderers = new Renderer[renderers.Count];
            renderers.CopyTo(applied.Renderers);
        }

        internal static void Clear() => _applied = new ConditionalWeakTable<MaterialFader, Applied>();
        internal static void SceneShutdownPrefix() => Clear();
    }
}
