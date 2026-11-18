using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using System.Threading;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

internal static class Program
{
    private const BindingFlags Flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
    private static int Main(string[] args)
    {
        if (args.Length != 3) throw new ArgumentException("WaterInputs.Experimental.dll, original Managed, BepInEx core required");
        AppDomain.CurrentDomain.AssemblyResolve += (_, e) =>
        {
            string name = new AssemblyName(e.Name).Name + ".dll";
            foreach (string dir in new[] { args[1], args[2], Path.GetDirectoryName(args[0])! })
            { string path = Path.Combine(dir, name); if (File.Exists(path)) return Assembly.LoadFrom(path); }
            return null;
        };
        string sandbox = Path.Combine(Path.GetTempPath(), "BlastedWaterInputs", Guid.NewGuid().ToString("N"));
        typeof(BepInEx.Paths).GetMethod("SetExecutablePath", Flags)!.Invoke(null,
            new object[] { Path.Combine(sandbox, "valheim.exe"), Path.Combine(sandbox, "BepInEx"), args[1], new[] { args[1], args[2] } });
        Assembly.LoadFrom(Path.Combine(args[1], "UnityEngine.CoreModule.dll"));
        Assembly.LoadFrom(Path.Combine(args[1], "UnityEngine.PhysicsModule.dll"));
        return (int)typeof(Program).Assembly.GetType("Checks", true)!.GetMethod("Run", Flags)!.Invoke(null, new object[] { args, sandbox })!;
    }
}

internal static class Checks
{
    private const BindingFlags Flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
    private delegate float WaveCall(object water, Vector3 point, float depth, Vector4 wind, float time, float small, float big);
    private delegate bool TryCall(Vector4 wind, Vector2[] dirs, Vector2[] tans);
    private static Type Module = null!, Water = null!;
    private static MethodInfo Wave = null!;
    private static FieldInfo Dirs = null!, Tans = null!;
    private static object Volume = null!;
    private static WaveCall Calculate = null!;
    private static TryCall Try = null!;
    private static int _checks, _normalizes, _observations;
    private static float _sink;
    private static Vector2 _expectedDirection, _expectedTangent;
    private static bool _observing, _reentrant;
    private static string Sandbox = null!;
    private static object? Call(string name, params object[] args) => Module.GetMethod(name, Flags)!.Invoke(null, args);
    private static void Check(bool value, string message) { _checks++; if (!value) throw new Exception(message); }
    private static void Enabled(bool value) => Module.GetField("_enabled", Flags)!.SetValue(null, value);
    [StructLayout(LayoutKind.Explicit)] private struct FloatBits { [FieldOffset(0)] internal float Value; [FieldOffset(0)] internal int Bits; }
    private static int Bits(float value) => new FloatBits { Value = value }.Bits;
    private static float Float(int bits) => new FloatBits { Bits = bits }.Value;
    private static bool Same(Vector2 a, Vector2 b) => Bits(a.x) == Bits(b.x) && Bits(a.y) == Bits(b.y);
    private static bool ShaderId(string __0, ref int __result) { __result = __0.Length; return false; }
    private static void Noop() { }
    private static void CountNormalize() { _normalizes++; }

    internal static int Run(string[] args, string sandbox)
    {
        Sandbox = sandbox;
        Assembly game = Assembly.LoadFrom(Path.Combine(args[1], "assembly_valheim.dll"));
        Assembly mod = Assembly.LoadFrom(args[0]);
        Module = mod.GetType("BlastedSwimmingTarredBugFix.WaterWaveInputs", true)!;
        mod.GetType("BlastedSwimmingTarredBugFix.LiquidStuckFixPlugin", true)!.GetProperty("Log", Flags)!
            .SetValue(null, BepInEx.Logging.Logger.CreateLogSource("WaterInputsTests"));
        Water = game.GetType("WaterVolume", true)!;
        Wave = Water.GetMethod("CalcWave", Flags, null, new[] { typeof(Vector3), typeof(float), typeof(Vector4), typeof(float), typeof(float), typeof(float) }, null)!;
        Dirs = Water.GetField("s_createWaveDirections", Flags)!; Tans = Water.GetField("s_createWaveTangents", Flags)!;
        Try = (TryCall)Module.GetMethod("TryApply", Flags)!.CreateDelegate(typeof(TryCall));
        var shader = new Harmony("blasted.tests.water.environment");
        shader.Patch(AccessTools.DeclaredMethod(typeof(Shader), "PropertyToID", new[] { typeof(string) }), prefix: new HarmonyMethod(typeof(Checks), nameof(ShaderId)));
        var ours = new Harmony("blasted.tests.water.production");
        var foreign = new Harmony("blasted.tests.water.foreign");
        var observer = new Harmony("blasted.tests.water.observer");
        try
        {
            var directions = (Vector2[])Dirs.GetValue(null)!;
            Tans.SetValue(null, directions.Select(v => new Vector2(-v.y, v.x)).ToArray());
            Volume = FormatterServices.GetUninitializedObject(Water);
            var dm = new DynamicMethod("OriginalPrivateWave", typeof(float), new[] { typeof(object), typeof(Vector3), typeof(float), typeof(Vector4), typeof(float), typeof(float), typeof(float) }, typeof(Checks).Module, true);
            ILGenerator il = dm.GetILGenerator(); il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Castclass, Water);
            for (int i = 1; i < 7; i++) il.Emit(OpCodes.Ldarg, i);
            il.Emit(OpCodes.Call, Wave); il.Emit(OpCodes.Ret); Calculate = (WaveCall)dm.CreateDelegate(typeof(WaveCall));
            Contract();
            var cfg = Config(false); Call("Install", ours, cfg);
            Check(!ours.GetPatchedMethods().Any(), "option OFF installs no patch");
            var samples = Samples();
            var expected = samples.Select(s => Snapshot(s)).ToArray();
            cfg = Config(null); Call("Install", ours, cfg);
            Check((bool)Module.GetField("_installed", Flags)!.GetValue(null)! && ours.GetPatchedMethods().Contains(Wave), "production default installation succeeds");
            Check(cfg[new ConfigDefinition("Runtime optimizations", "WaterWaveInputs")].BoxedValue.Equals(true), "default is true");
            for (int repeat = 0; repeat < 2; repeat++)
                for (int i = 0; i < samples.Length; i++) Compare(Snapshot(samples[i]), expected[i], "original wave bit equality " + i);
            var ordinary = new Vector4(0.34513f, 0f, 0.78945f, 0.7f);
            var a = new Vector2[10]; var b = new Vector2[10];
            Check(Try(ordinary, a, b) && Try(ordinary, a, b), "eligible exact input hits after initial call");
            Check(!Try(new Vector4(float.NaN, 0, 1, 1), a, b) && !Try(new Vector4(1, 0, float.PositiveInfinity, 1), a, b), "NaN/infinity use original block");
            Check(!Try(ordinary, null!, b) && !Try(ordinary, a, null!) && !Try(ordinary, new Vector2[0], b) && !Try(ordinary, a, new Vector2[0]) && !Try(ordinary, a, a), "malformed/aliased arrays use original block");
            bool workerFast = true; var worker = new Thread(() => workerFast = Try(ordinary, a, b)); worker.Start(); worker.Join();
            Check(!workerFast, "non-installation thread uses original block");
            cfg[new ConfigDefinition("Runtime optimizations", "WaterWaveInputs")].BoxedValue = false;
            Check(Try(ordinary, a, b), "local restart option is not read on math path");
            MalformedArrayParity();
            ObserveTiming(observer, ordinary);
            foreign.Patch(AccessTools.DeclaredMethod(typeof(Vector2), "Normalize"), prefix: new HarmonyMethod(typeof(Checks), nameof(CountNormalize)));
            Check(!Try(ordinary, a, b), "late Normalize hook is never skipped by cache");
            // Mono may already have inlined Normalize in the compiled CalcWave fallback.
            // A harmless patch regenerates the same original block after the late hook;
            // the cache must not skip the now-observable original call.
            foreign.Patch(Wave, prefix: new HarmonyMethod(typeof(Checks), nameof(Noop)));
            _normalizes = 0; Snapshot(samples[0]); Check(_normalizes > 0, "original normalization executes late hook after caller recompile");
            foreign.UnpatchSelf(); Check(Try(ordinary, a, b), "normalization recovers after foreign hook removed");
            foreign.Patch(Wave, prefix: new HarmonyMethod(typeof(Checks), nameof(Reenter)));
            var reference = Snapshot(samples[0]); Enabled(false); var original = Snapshot(samples[0]); Enabled(true);
            Compare(reference, original, "CalcWave prefix reentrancy preserves outer result"); foreign.UnpatchSelf();
            Call("Stop"); Check(!Try(ordinary, a, b), "stopped helper leaves original block active"); ours.UnpatchSelf();
            foreign.Patch(AccessTools.PropertyGetter(typeof(Vector2), "magnitude"), prefix: new HarmonyMethod(typeof(Checks), nameof(Noop)));
            Call("Install", ours, Config(null));
            Check(!ours.GetPatchedMethods().Any() && foreign.GetPatchedMethods().Any(), "preexisting dependent hook refuses only module and survives rollback"); foreign.UnpatchSelf();
            Benchmarks(ours);
            Console.WriteLine($"PASS: {_checks} original client/server water checks; MVID={game.ManifestModule.ModuleVersionId}");
            Console.WriteLine("Actual private CalcWave and its original ten-wave math run; Shader.PropertyToID is the only engine environment shim. No Unity volume/physics/world or gameplay performance execution.");
            return 0;
        }
        finally { Call("Stop"); ours.UnpatchSelf(); foreign.UnpatchSelf(); observer.UnpatchSelf(); shader.UnpatchSelf(); }
    }

    private struct Sample { internal Vector3 Point; internal float Depth, Time, Small, Big; internal Vector4 Wind; }
    private struct Result { internal int Height; internal Vector2 Direction, Tangent; internal Type? Error; }
    private static Sample[] Samples()
    {
        var winds = new List<Vector4>();
        foreach (float x in new[] { 0f, Float(unchecked((int)0x80000000)), 1f, -1f, 1E-7f, -1E-30f, float.MaxValue, float.NaN, float.PositiveInfinity })
            foreach (float z in new[] { 0f, Float(unchecked((int)0x80000000)), 0.125f, -0.71f, 1E-6f, float.NegativeInfinity }) winds.Add(new Vector4(x, 17f, z, 0.72f));
        var random = new System.Random(7711); for (int i = 0; i < 128; i++) winds.Add(new Vector4((float)random.NextDouble() * 2 - 1, 0f, (float)random.NextDouble() * 2 - 1, (float)random.NextDouble()));
        return winds.SelectMany((wind, i) => new[] { 0f, 0.31f, 1f }).Select((depth, i) => new Sample {
            Point = new Vector3((i % 37 - 18) * 203.71f, i % 7, (i % 23 - 11) * 531.22f), Wind = winds[i / 3],
            Depth = depth, Time = i * 41.113f, Small = (i % 3) * 0.43f, Big = (i % 7) / 6f }).ToArray();
    }
    private static Result Snapshot(Sample sample)
    {
        var result = new Result();
        try { result.Height = Bits(Calculate(Volume, sample.Point, sample.Depth, sample.Wind, sample.Time, sample.Small, sample.Big)); }
        catch (Exception ex) { result.Error = ex.GetType(); }
        var d = Dirs.GetValue(null) as Vector2[]; var t = Tans.GetValue(null) as Vector2[];
        if (d != null && d.Length > 0) result.Direction = d[0]; if (t != null && t.Length > 0) result.Tangent = t[0]; return result;
    }
    private static void Compare(Result actual, Result expected, string message) =>
        Check(actual.Height == expected.Height && actual.Error == expected.Error && Same(actual.Direction, expected.Direction) && Same(actual.Tangent, expected.Tangent), message);
    private static ConfigFile Config(bool? enabled)
    {
        var config = new ConfigFile(Path.Combine(Sandbox, Guid.NewGuid().ToString("N") + ".cfg"), false) { SaveOnConfigSet = false };
        if (enabled.HasValue) config.Bind("Runtime optimizations", "WaterWaveInputs", enabled.Value).Value = enabled.Value; return config;
    }
    private static void Contract()
    {
        Call("ValidateDependencies"); var original = PatchProcessor.GetOriginalInstructions(Wave);
        Check((int)Call("ValidateWave", original)! == 33, "exact pure initial block boundary");
        var dm = new DynamicMethod("CheckWaveShape", typeof(void), Type.EmptyTypes, true);
        var rewritten = ((IEnumerable<CodeInstruction>)Call("Transpile", original, dm.GetILGenerator())!).ToList();
        Check(rewritten.Count == original.Count + 5 && original.Zip(rewritten.Skip(5), (a,b) => a.opcode == b.opcode && Equals(a.operand,b.operand) && a.blocks.Count == b.blocks.Count).All(x=>x), "entire original body retained as fallback");
        foreach (int index in new[] { 0, 4, 10, 15, 16, 23, 28, 32, 34 })
        {
            var bad = original.Select(c => new CodeInstruction(c)).ToList(); bad[index].opcode = OpCodes.Nop; bad[index].operand = null;
            bool rejected = false; try { Call("ValidateWave", bad); } catch (TargetInvocationException ex) { rejected = ex.InnerException is InvalidOperationException; }
            Check(rejected, "changed input contract rejected " + index);
            var fallback = ((IEnumerable<CodeInstruction>)Call("Transpile", bad, dm.GetILGenerator())!).ToList();
            Check(fallback.SequenceEqual(bad), "unrecognized current IL remains untouched " + index);
        }
        var branch = original.Select(c => new CodeInstruction(c)).ToList(); branch[6].labels.Add(dm.GetILGenerator().DefineLabel());
        bool refused = false; try { Call("ValidateWave", branch); } catch (TargetInvocationException) { refused = true; }
        Check(refused, "branch into skipped block rejected");
    }
    private static void MalformedArrayParity()
    {
        Vector2[] directions = (Vector2[])Dirs.GetValue(null)!, tangents = (Vector2[])Tans.GetValue(null)!;
        Sample s = Samples()[27];
        try
        {
            foreach(int mode in Enumerable.Range(0,5))
            {
                Result[] result = new Result[2];
                for(int fast=0;fast<2;fast++)
                {
                    Vector2[] d = directions.ToArray(), t = tangents.ToArray();
                    if(mode==0)d=null!;if(mode==1)d=new Vector2[0];if(mode==2)t=null!;if(mode==3)t=new Vector2[0];if(mode==4)t=d;
                    Dirs.SetValue(null,d);Tans.SetValue(null,t);Enabled(fast==1);result[fast]=Snapshot(s);
                }
                Compare(result[1],result[0],"original exception/partial writes/alias semantics "+mode);
            }
        }
        finally{Dirs.SetValue(null,directions);Tans.SetValue(null,tangents);Enabled(true);}
    }
    private static void ObserveTiming(Harmony observer,Vector4 wind)
    {
        var d=new Vector2(wind.x,wind.z);d.Normalize();_expectedDirection=d;_expectedTangent=new Vector2(-d.y,d.x);
        observer.Patch(AccessTools.DeclaredMethod(Water,"CreateWave"),prefix:new HarmonyMethod(typeof(Checks),nameof(Observe)));
        _observing=true;_observations=0;
        Calculate(Volume,new Vector3(1,0,2),0.8f,wind,12f,0.25f,0.61f);
        Calculate(Volume,new Vector3(1,0,2),0.8f,wind,12f,0.25f,0.61f);
        _observing=false;Check(_observations==20,"all ten original waves execute on each miss/hit");observer.UnpatchSelf();
    }
    private static void Observe()
    {
        if(!_observing)return;_observations++;
        Check(Same(((Vector2[])Dirs.GetValue(null)!)[0],_expectedDirection)&&Same(((Vector2[])Tans.GetValue(null)!)[0],_expectedTangent),"direction/tangent writes precede every original CreateWave");
    }
    private static void Reenter()
    {
        if(_reentrant)return;_reentrant=true;
        try{Calculate(Volume,new Vector3(11,0,-22),0.4f,new Vector4(0.15f,0,-0.8f,0.6f),7f,0.3f,0.9f);}finally{_reentrant=false;}
    }
    private static void Benchmarks(Harmony owner)
    {
        foreach(int mode in new[]{0,1,2})
        {
            Call("Stop");owner.UnpatchSelf();double original=Median(()=>Timed(mode,100000));
            Call("Install",owner,Config(null));Check((bool)Module.GetField("_installed",Flags)!.GetValue(null)!,"benchmark reinstallation succeeds");
            double fast=Median(()=>Timed(mode,100000));
            Console.WriteLine($"ADVISORY private CalcWave mode={mode} (0=stable,1=alternating,2=changing), 100000 calls original={original:F2}ms input-reuse={fast:F2}ms ratio={fast/original:F3}");
            Call("Stop");owner.UnpatchSelf();owner.Patch(Wave,transpiler:new HarmonyMethod(typeof(Checks),nameof(LocalAddresses)));
            double local=Median(()=>Timed(mode,100000));
            owner.UnpatchSelf();double originalAgain=Median(()=>Timed(mode,100000));
            Console.WriteLine($"ADVISORY private CalcWave mode={mode}, local-address-only={local:F2}ms original-after={originalAgain:F2}ms ratio-to-original-average={local/((original+originalAgain)/2):F3}");
            Call("Install",owner,Config(null));
        }
        MethodInfo? allocated=typeof(GC).GetMethod("GetAllocatedBytesForCurrentThread",Type.EmptyTypes);
        if(allocated!=null)
        {
            var read=(Func<long>)allocated.CreateDelegate(typeof(Func<long>));
            RunCalls(0,1000);long before=read();RunCalls(0,100000);long bytes=read()-before;
            Check(bytes==0,"steady actual private CalcWave allocates no managed bytes");
            Console.WriteLine("ALLOCATION actual private CalcWave input-reuse, 100000 calls: "+bytes+" bytes");
        }
    }
    private static IEnumerable<CodeInstruction> LocalAddresses(IEnumerable<CodeInstruction> instructions)
    {
        var code=instructions.ToList();Call("ValidateWave",code);
        // The original call stays in place and the direction field is re-read after
        // Normalize. Tangent X is written before reading direction X (alias case).
        // Only repeat address resolution without an intervening call is shared.
        var result=new List<CodeInstruction>();result.AddRange(code.Take(3));result.Add(new CodeInstruction(OpCodes.Dup));
        result.AddRange(code.Skip(3).Take(3));result.Add(new CodeInstruction(OpCodes.Dup));
        result.AddRange(code.Skip(9).Take(3));result.Add(code[15]);
        result.AddRange(code.Skip(16).Take(3));result.Add(new CodeInstruction(OpCodes.Dup));
        result.AddRange(code.Skip(19).Take(6));result.AddRange(code.Skip(28));return result;
    }
    private static double Median(Func<double> sample){sample();var v=new double[5];for(int i=0;i<v.Length;i++)v[i]=sample();Array.Sort(v);return v[2];}
    private static double Timed(int mode,int count)
    {
        var watch=Stopwatch.StartNew();RunCalls(mode,count);return watch.Elapsed.TotalMilliseconds;
    }
    private static void RunCalls(int mode,int count)
    {
        float sum=0;
        for(int i=0;i<count;i++)
        {
            float x=mode==2?((i%257)-128)*0.0031f:mode==1&&(i&1)!=0?-0.2112f:0.34513f;
            float z=mode==2?((i%409)-204)*0.0027f:mode==1&&(i&1)!=0?0.5233f:0.78945f;
            sum+=Calculate(Volume,new Vector3(i%31,0,i%19),0.8f,new Vector4(x,0,z,0.72f),i*0.005f,0.6f,0.7f);
        }
        _sink=sum;
    }
}
