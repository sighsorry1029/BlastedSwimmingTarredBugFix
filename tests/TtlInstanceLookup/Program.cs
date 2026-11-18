using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.Serialization;
using System.Runtime.InteropServices;
using BepInEx.Logging;
using HarmonyLib;
internal static class Program
{
 [DllImport("mono-2.0-sgen.dll", CallingConvention=CallingConvention.Cdecl)] static extern void mono_add_internal_call(string name, IntPtr callback);
 [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int OffsetCall();
 static readonly OffsetCall ObjectOffset = () => 0;
 const BindingFlags F=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Static|BindingFlags.Instance;
 static int Main(string[] args)
 {
  if(args.Length!=3)throw new ArgumentException("final mod DLL, original Managed, Bep core");
  AppDomain.CurrentDomain.AssemblyResolve+=(_,e)=>{string name=new AssemblyName(e.Name).Name+".dll";foreach(string dir in new[]{args[1],args[2],Path.GetDirectoryName(args[0])!}){string p=Path.Combine(dir,name);if(File.Exists(p))return Assembly.LoadFrom(p);}return null;};
  string sandbox=Path.Combine(Path.GetTempPath(),"BlastedTtlLookup",Guid.NewGuid().ToString("N"));
  typeof(BepInEx.Paths).GetMethod("SetExecutablePath",F)!.Invoke(null,new object[]{Path.Combine(sandbox,"valheim.exe"),Path.Combine(sandbox,"BepInEx"),args[1],new[]{args[1],args[2]}});
  Type ht=typeof(BepInEx.Paths).Assembly.GetType("BepInEx.ThreadingHelper",true)!;object helper=FormatterServices.GetUninitializedObject(ht);ht.GetField("_invokeLock",F)!.SetValue(helper,new object());ht.GetProperty("Instance",F)!.SetValue(null,helper);
  // No Unity player is loaded. Supply only the static native offset initializer;
  // live-object/transform positives are separately tested through the reader adapter.
  mono_add_internal_call("UnityEngine.Object::GetOffsetOfInstanceIDInCPlusPlusObject",Marshal.GetFunctionPointerForDelegate(ObjectOffset));
  try{return (int)typeof(Program).Assembly.GetType("Checks",true)!.GetMethod("Run",F)!.Invoke(null,new object[]{args,sandbox})!;}finally{ht.GetProperty("Instance",F)!.SetValue(null,null);}
 }
}
internal static class Checks
{
 const BindingFlags F=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Static|BindingFlags.Instance;
 delegate bool QueryCall(ZNetScene s,Vector2s q,out bool r);delegate void BeginCall(out bool s);delegate Exception? FinishCall(Exception? e,bool s);
 static Type M=null!,C=null!;static QueryCall Try=null!;static BeginCall Begin=null!;static FinishCall Finish=null!;
 static AccessTools.FieldRef<ZNetScene,Dictionary<ZDO,ZNetView>> Instances=null!;
 static int checks,reads,destroys,queryCalls;static bool sink;static Action? DuringRead;
 sealed class Row{internal ZDO Key=null!;internal ZNetView View=null!;internal Vector2s Sector;internal bool Alive=true;}
 sealed class Identity:IEqualityComparer<ZNetView>{public bool Equals(ZNetView? a,ZNetView? b)=>ReferenceEquals(a,b);public int GetHashCode(ZNetView a)=>System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(a);}
 static readonly Dictionary<ZNetView,Row> Rows=new(new Identity());
 static object? Call(string n,params object[] a)=>M.GetMethod(n,F)!.Invoke(null,a);
 static void Check(bool v,string m){checks++;if(!v)throw new Exception(m);}
 static bool Enabled=>(bool)M.GetField("_enabled",F)!.GetValue(null)!;
 static MethodInfo Ttl=>AccessTools.DeclaredMethod(typeof(ZoneSystem),"UpdateTTL",new[]{typeof(float)});
 static MethodInfo QueryMethod=>AccessTools.DeclaredMethod(typeof(ZNetScene),"HaveInstanceInSector",new[]{typeof(Vector2s)});
 static Vector2s Sector(int x)=>new(x,0);
 internal static int Run(string[] args,string sandbox)
 {
  Assembly mod=Assembly.LoadFrom(args[0]);M=mod.GetType("BlastedSwimmingTarredBugFix.TtlInstanceLookup",true)!;C=mod.GetType("BlastedSwimmingTarredBugFix.TtlInstanceLookupContract",true)!;
  mod.GetType("BlastedSwimmingTarredBugFix.LiquidStuckFixPlugin",true)!.GetProperty("Log",F)!.SetValue(null,Logger.CreateLogSource("TtlTests"));
  Try=(QueryCall)M.GetMethod("TryQuery",F)!.CreateDelegate(typeof(QueryCall));Begin=(BeginCall)M.GetMethod("Begin",F)!.CreateDelegate(typeof(BeginCall));Finish=(FinishCall)M.GetMethod("Finish",F)!.CreateDelegate(typeof(FinishCall));Instances=AccessTools.FieldRefAccess<ZNetScene,Dictionary<ZDO,ZNetView>>("m_instances");
  var ours=new Harmony("blasted.tests.ttl.production");var foreign=new Harmony("blasted.tests.ttl.foreign");FieldInfo reader=M.GetField("_readSector",F)!;object original=reader.GetValue(null)!;
  try
  {
   Contracts();Call("Install",ours);Check(Enabled,"automatic install");Call("Stop");Check(!Enabled,"stop before reinstall");ours.UnpatchSelf();Call("Install",ours);Check(Enabled,"automatic reinstall");OriginalTtl();
   reader.SetValue(null,Delegate.CreateDelegate(reader.FieldType,typeof(Checks).GetMethod(nameof(Read),F)!));ScopeCases();MutationCases();ForeignCases(foreign);Timing();Call("Stop");Check(!Enabled,"stop");ours.UnpatchSelf();
   foreign.Patch(QueryMethod,prefix:new HarmonyMethod(typeof(Checks),nameof(Noop)));Call("Install",ours);Check(!Enabled,"preexisting hook prevents install");Check(Harmony.GetPatchInfo(QueryMethod).Owners.Contains(foreign.Id),"foreign owner preserved");
   System.Console.WriteLine("PASS checks="+checks+" mod="+args[0]);return 0;
  }
  finally{reader.SetValue(null,original);Call("Stop");ours.UnpatchSelf();foreign.UnpatchSelf();}
 }
 static void Contracts()
 {
  var deps=(MethodBase[])C.GetMethod("Validate",F)!.Invoke(null,null)!;Check(deps.Length>10,"original contracts");var codes=PatchProcessor.GetOriginalInstructions(Ttl).ToList();var rewritten=((IEnumerable<CodeInstruction>)Call("Transpile",codes)!).ToList();Check(codes.Count==rewritten.Count,"same instruction count");
  for(int i=0;i<codes.Count;i++){if(!codes[i].Calls(QueryMethod))Check(codes[i].opcode==rewritten[i].opcode&&Equals(codes[i].operand,rewritten[i].operand),"unchanged TTL instruction");Check(codes[i].labels.SequenceEqual(rewritten[i].labels)&&codes[i].blocks.SequenceEqual(rewritten[i].blocks),"labels/regions preserved");}
  foreach(string kind in new[]{"add","branch","query","destroy"})
  {var changed=codes.Select(c=>new CodeInstruction(c)).ToList();int at=kind=="add"?changed.FindIndex(c=>c.opcode==OpCodes.Add):kind=="branch"?changed.FindIndex(c=>c.opcode.FlowControl==FlowControl.Cond_Branch):kind=="query"?changed.FindIndex(c=>c.Calls(QueryMethod)):changed.FindIndex(c=>c.operand is MethodInfo m&&m.Name=="Destroy");Check(at>=0,"mutation found "+kind);changed[at].opcode=OpCodes.Nop;changed[at].operand=null;bool rejected=false;try{Call("Transpile",changed);}catch(TargetInvocationException e)when(e.InnerException is InvalidOperationException){rejected=true;}Check(rejected,"mutation rejected "+kind);}
  codes.Insert(0,new CodeInstruction(OpCodes.Nop));Check(((IEnumerable<CodeInstruction>)Call("Transpile",codes)!).Any(),"irrelevant NOP accepted");
 }
 static bool SuppressDestroy(){destroys++;return false;}static void CountQuery()=>queryCalls++;static bool Occupied(ref bool __result){__result=true;return false;}static void Noop(){}
 static void OriginalTtl()
 {
  var native=new Harmony("blasted.tests.ttl.environment");var occupied=new Harmony("blasted.tests.ttl.occupied");
  native.Patch(AccessTools.DeclaredMethod(typeof(UnityEngine.Object),"Destroy",new[]{typeof(UnityEngine.Object),typeof(float)}),prefix:new HarmonyMethod(typeof(Checks),nameof(SuppressDestroy)));
  native.Patch(M.GetMethod("SharedQuery",F),prefix:new HarmonyMethod(typeof(Checks),nameof(CountQuery)));FieldInfo singleton=AccessTools.Field(typeof(ZNetScene),"s_instance");
  try
  {
   singleton.SetValue(null,Fixture(0));object zone=FormatterServices.GetUninitializedObject(typeof(ZoneSystem));var zones=(IDictionary)Activator.CreateInstance(AccessTools.Field(typeof(ZoneSystem),"m_zones").FieldType)!;AccessTools.Field(typeof(ZoneSystem),"m_zones").SetValue(zone,zones);AccessTools.Field(typeof(ZoneSystem),"m_zoneTTL").SetValue(zone,10f);
   Ttl.Invoke(zone,new object[]{2f});Check(queryCalls==0,"empty TTL no queries");Type dt=zones.GetType().GetGenericArguments()[1];object data=FormatterServices.GetUninitializedObject(dt);AccessTools.Field(dt,"m_ttl").SetValue(data,1f);zones.Add(Sector(0),data);
   Ttl.Invoke(zone,new object[]{2f});Check(queryCalls==0&&(float)AccessTools.Field(dt,"m_ttl").GetValue(data)! ==3f,"unexpired TTL increment");zones.Clear();for(int i=0;i<4;i++){data=FormatterServices.GetUninitializedObject(dt);AccessTools.Field(dt,"m_ttl").SetValue(data,11f);zones.Add(Sector(i),data);}
   Ttl.Invoke(zone,new object[]{2f});Check(queryCalls==1&&destroys==1&&zones.Count==3,"one negative unload and break");foreach(object item in zones.Values)Check((float)AccessTools.Field(dt,"m_ttl").GetValue(item)! ==13f,"all TTLs increment before removal");
   occupied.Patch(QueryMethod,prefix:new HarmonyMethod(typeof(Checks),nameof(Occupied)));Ttl.Invoke(zone,new object[]{2f});Check(queryCalls==4&&destroys==1&&zones.Count==3,"foreign results preserved");
  }
  finally{singleton.SetValue(null,null);occupied.UnpatchSelf();native.UnpatchSelf();}
 }
 static ZNetScene Fixture(int n,Func<int,int>? sector=null)
 {
  Rows.Clear();var s=(ZNetScene)FormatterServices.GetUninitializedObject(typeof(ZNetScene));Instances(s)=new Dictionary<ZDO,ZNetView>();
  for(int i=0;i<n;i++){var key=(ZDO)FormatterServices.GetUninitializedObject(typeof(ZDO));key.m_uid=new ZDOID(42,(uint)(i+1));var view=(ZNetView)FormatterServices.GetUninitializedObject(typeof(ZNetView));Rows.Add(view,new Row{Key=key,View=view,Sector=Sector(sector?.Invoke(i)??i%3)});Instances(s).Add(key,view);}return s;
 }
 static bool Read(ZNetView v,out Vector2s s){reads++;DuringRead?.Invoke();Row r=Rows[v];s=r.Sector;return r.Alive&&!v.m_distant;}
 static bool Reference(ZNetScene s,Vector2s q){foreach(var p in Instances(s))if(Read(p.Value,out Vector2s a)&&a==q)return true;return false;}
 static bool Query(ZNetScene s,Vector2s q)=>Try(s,q,out bool r)?r:Reference(s,q);
 static void ScopeCases()
 {
  var s=Fixture(24);Begin(out bool state);reads=0;Check(!Try(s,Sector(0),out _)&&reads==0,"first query no scans");Check(!Try(s,Sector(0),out _)&&reads==0,"second query no scans");Check(!Try(s,Sector(0),out _)&&reads==0,"third query no scans");Check(Try(s,Sector(0),out bool r)&&r&&reads==1,"fourth query early exit");Check(Try(s,Sector(0),out r)&&r&&reads==2,"witness revalidated");Check(Try(s,Sector(9),out r)&&!r&&reads==25,"negative after full scan");Finish(null,state);Check(((IDictionary)M.GetField("Seen",F)!.GetValue(null)!).Count==0,"scope release");Check(!Try(s,Sector(0),out _),"outside scope");
  Begin(out state);for(int q=0;q<6;q++)Check(Query(s,Sector(q))==Reference(s,Sector(q)),"exact fixture "+q);Finish(null,state);
  Begin(out state);Begin(out bool nested);Check(!Try(s,Sector(0),out _),"nested fallback");Finish(null,nested);Check(!Try(s,Sector(0),out _),"outer stays invalid");Finish(null,state);
  s=Fixture(2050,i=>i);Begin(out state);Try(s,Sector(0),out _);Try(s,Sector(0),out _);Try(s,Sector(0),out _);Check(!Try(s,Sector(3000),out _),"cap safe fallback");Finish(null,state);
 }
 static void MutationCases()
 {
  foreach(string kind in new[]{"replace","clear","registry","uid","move","distant","dead","scene"})
  {
   var s=Fixture(6);Row row=Rows.Values.First();Begin(out bool state);Try(s,Sector(0),out _);Try(s,Sector(0),out _);Try(s,Sector(0),out _);Check(Try(s,Sector(0),out bool yes)&&yes,"prime "+kind);
   switch(kind){case "replace":Instances(s)[row.Key]=(ZNetView)FormatterServices.GetUninitializedObject(typeof(ZNetView));break;case "clear":Instances(s).Clear();break;case "registry":Instances(s)=new Dictionary<ZDO,ZNetView>();break;case "uid":row.Key.m_uid=new ZDOID(43,99);break;case "move":row.Sector=Sector(10);break;case "distant":row.View.m_distant=true;break;case "dead":row.Alive=false;break;case "scene":s=Fixture(1);break;}
   Check(!Try(s,Sector(0),out _),"mutation fallback "+kind);Finish(null,state);
  }
  var current=Fixture(2);Begin(out bool outer);Try(current,Sector(0),out _);Try(current,Sector(0),out _);Try(current,Sector(0),out _);DuringRead=()=>{DuringRead=null;Try(current,Sector(0),out _);};Check(!Try(current,Sector(0),out _),"reader reentrancy fallback");Finish(null,outer);
  Begin(out outer);Try(current,Sector(0),out _);Try(current,Sector(0),out _);Try(current,Sector(0),out _);var error=new InvalidOperationException("reader failure");DuringRead=()=>throw error;bool propagated=false;try{Try(current,Sector(0),out _);}catch(InvalidOperationException caught){propagated=ReferenceEquals(caught,error);}finally{DuringRead=null;}Check(propagated&&ReferenceEquals(Finish(error,outer),error),"reader exception preserved");
 }
 static void ForeignCases(Harmony foreign)
 {
  foreach(MethodInfo m in new[]{Ttl,QueryMethod,AccessTools.DeclaredMethod(typeof(ZoneSystem),"GetZone",new[]{typeof(UnityEngine.Vector3)})}){var s=Fixture(4);Begin(out bool state);Try(s,Sector(0),out _);Try(s,Sector(0),out _);Try(s,Sector(0),out _);foreign.Patch(m,prefix:new HarmonyMethod(typeof(Checks),nameof(Noop)));Check(!Try(s,Sector(0),out _),"late hook fallback "+m.Name);Finish(null,state);foreign.UnpatchSelf();}
 }
 static void Timing()
 {
  // Same managed reader and typed private field accessor. No Unity native timing claim.
  foreach(int n in new[]{64,2048})foreach(string shape in new[]{"early","late","negative"})foreach(int k in new[]{0,1,2,3,4,16})
  {
   if(shape=="negative"&&(k==0||k==16))continue;
   var s=Fixture(n,i=>shape=="late"?(i<n-32?40:i-(n-32)):i%32);var queries=Enumerable.Range(0,k).Select(i=>Sector(shape=="negative"&&i==k-1?99:31-i)).ToArray();const int iterations=300;double[] original=new double[5],shared=new double[5];int or=0,sr=0;
   for(int warm=0;warm<20;warm++){Begin(out bool state);foreach(var q in queries)sink=Query(s,q);Finish(null,state);}
   for(int run=0;run<5;run++)for(int mode=0;mode<2;mode++)
   {reads=0;var watch=Stopwatch.StartNew();for(int i=0;i<iterations;i++){bool state=false;if(mode==1)Begin(out state);foreach(var q in queries)sink=mode==1?Query(s,q):Reference(s,q);if(mode==1)Finish(null,state);}watch.Stop();(mode==1?shared:original)[run]=watch.Elapsed.TotalMilliseconds*1000/iterations;if(mode==1)sr=reads/iterations;else or=reads/iterations;}
   Array.Sort(original);Array.Sort(shared);System.Console.WriteLine($"TIMING n={n} {shape} q={k}: original_us={original[2]:F3} shared_us={shared[2]:F3} reads={or}/{sr}");
  }
 }
}
namespace BlastedSwimmingTarredBugFix{internal static class LiquidStuckFixPlugin{internal static ManualLogSource Log=Logger.CreateLogSource("TTL-linked-fixture");}}



