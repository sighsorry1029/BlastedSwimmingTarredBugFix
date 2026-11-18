using System;
using System.Linq;

// Managed state fixtures, not Unity native objects. Getter counts exercise the
// emitted production transformation without relying on the Unity native engine.
namespace UnityEngine
{
    public class Object
    {
        public bool Alive = true;
        public int Identity;
        public static implicit operator bool(Object? item) => item != null && item.Alive;
        public override bool Equals(object? item) => item is Object other && other.Identity == Identity;
        public override int GetHashCode() => Identity;
    }
    public class Component : Object
    {
        public readonly Transform TransformValue = new();
        public int TransformReads;
        public Transform transform { get { ++TransformReads; return TransformValue; } }
        public WearNTear? Support;
        public int LookupCount;
        public T GetComponentInParent<T>() where T : class
        {
            ++LookupCount;
            return (Support as T)!;
        }
    }
    public sealed class Collider : Component { }
    public sealed class Transform
    {
        public Vector3 Position;
        public Quaternion Rotation;
        public Vector3 position => Position;
        public Quaternion rotation => Rotation;
    }
    public struct Vector3
    {
        public float x, y, z;
        public Vector3(float x, float y, float z) { this.x = x; this.y = y; this.z = z; }
        public static Vector3 operator +(Vector3 a, Vector3 b) => new(a.x + b.x, a.y + b.y, a.z + b.z);
    }
    public struct Quaternion
    {
        public float Scale;
        public static Vector3 operator *(Quaternion q, Vector3 v) => new(v.x * q.Scale, v.y * q.Scale, v.z * q.Scale);
    }
}

public sealed class WearNTear : UnityEngine.Component
{
    private UnityEngine.Collider[] m_colliders = Array.Empty<UnityEngine.Collider>();
    private UnityEngine.Vector3 m_comOffset = new(1f, 2f, 3f);
    internal UnityEngine.Collider[] Candidates = Array.Empty<UnityEngine.Collider>();
    internal bool CachedSupportStillValid = false;
    internal int Calculations;
    internal int Result;
    private void Awake() { }
    private void OnDestroy() { }
    private void SetupColliders() { }
    private UnityEngine.Vector3 GetCOM() => transform.position + transform.rotation * m_comOffset;

    private void UpdateSupport()
    {
        if (CachedSupportStillValid) return;
        ++Calculations;
        foreach (UnityEngine.Collider candidate in Candidates)
        {
            if (m_colliders.Contains(candidate)) continue;
            WearNTear owner = candidate.GetComponentInParent<WearNTear>();
            if (owner) ++Result;
        }
        foreach (UnityEngine.Collider candidate in Candidates)
        {
            if (m_colliders.Contains(candidate)) continue;
            WearNTear owner = candidate.GetComponentInParent<WearNTear>();
            if (owner) ++Result;
        }
    }
}

namespace BlastedSwimmingTarredBugFix
{
    internal static class LiquidStuckFixPlugin
    {
        internal sealed class Logger
        {
            internal void LogInfo(string message) { }
            internal void LogWarning(string message) { }
            internal void LogError(string message) { }
        }
        internal static readonly Logger Log = new();
    }
}
