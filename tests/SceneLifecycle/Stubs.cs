// State-machine fixtures only. No Unity player or original game method execution is claimed here.
namespace UnityEngine
{
    public class Object
    {
        public bool Alive = true;
        public bool ThrowOnDestroy;
        public static implicit operator bool(Object? value) => value is not null && value.Alive;
        public static void Destroy(Object value)
        {
            if (value.ThrowOnDestroy) throw new InvalidOperationException("Injected destroy failure");
            value.Alive = false;
        }
    }
    public sealed class GameObject : Object { }
    public readonly struct Vector3 { }
    public static class Time
    {
        public static int frameCount;
        public static float realtimeSinceStartup;
    }
}
public readonly struct ZDOID : IEquatable<ZDOID>
{
    public readonly int Value;
    public ZDOID(int value) => Value = value;
    public bool Equals(ZDOID other) => Value == other.Value;
    public override bool Equals(object? other) => other is ZDOID id && Equals(id);
    public override int GetHashCode() => Value;
    public static bool operator ==(ZDOID left, ZDOID right) => left.Equals(right);
    public static bool operator !=(ZDOID left, ZDOID right) => !left.Equals(right);
}
public sealed class ZDO : IEquatable<ZDO>
{
    public ZDOID m_uid;
    public bool Persistent = true;
    public bool Created = true;
    public bool Owned = true;
    public bool IsOwner() => Owned;
    public bool Equals(ZDO? other) => other != null && m_uid == other.m_uid;
    public override bool Equals(object? obj) => obj is ZDO other && Equals(other);
    public override int GetHashCode() => m_uid.GetHashCode();
}
public sealed class ZDOMan
{
    public static ZDOMan instance = new();
    public readonly Dictionary<ZDOID, ZDO> Objects = new();
    public readonly List<ZDOID> DestroyQueue = new();
    public ZDOID? ThrowOnDestroy;
    public ZDO? GetZDO(ZDOID id) => Objects.TryGetValue(id, out var zdo) ? zdo : null;
    public void DestroyZDO(ZDO zdo)
    {
        if (ThrowOnDestroy == zdo.m_uid) throw new InvalidOperationException("Injected enqueue failure");
        DestroyQueue.Add(zdo.m_uid);
    }
}
public sealed class ZNetView : UnityEngine.Object
{
    private ZDO? m_zdo;
    public readonly UnityEngine.GameObject gameObject = new();
    public ZNetView(ZDO zdo) => m_zdo = zdo;
    public ZDO? GetZDO() => m_zdo;
    public void ReplaceZdo(ZDO zdo) => m_zdo = zdo;
}
public sealed class ZNetScene : UnityEngine.Object
{
    public static ZNetScene instance = new();
    private Dictionary<ZDO, ZNetView> m_instances = new();
    public Dictionary<ZDO, ZNetView> Instances => m_instances;
}
public sealed class ZNet : UnityEngine.Object
{
    public static ZNet instance = new();
    public bool Dedicated;
    public bool IsDedicated() => Dedicated;
}
public sealed class Player : UnityEngine.Object
{
    public static Player? m_localPlayer = new();
    public bool Teleporting;
    public bool IsTeleporting() => Teleporting;
}
public sealed class ZoneSystem : UnityEngine.Object
{
    public static ZoneSystem instance = new();
    public bool Loaded = true;
    public static int GetZone(UnityEngine.Vector3 point) => 0;
    public bool IsZoneLoaded(int zone) => Loaded;
}
namespace BlastedSwimmingTarredBugFix
{
    internal static class LiquidStuckFixPlugin
    {
        internal sealed class Logger
        {
            public readonly List<string> Warnings = new();
            public void LogWarning(string text) => Warnings.Add(text);
        }
        internal static readonly Logger Log = new();
    }
}
