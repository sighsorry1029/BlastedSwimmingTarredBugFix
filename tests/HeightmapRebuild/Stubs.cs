using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace UnityEngine
{
    public struct Vector3
    {
        public float x, y, z;
        public Vector3(float x, float y, float z) { this.x = x; this.y = y; this.z = z; }
    }
}

public sealed class Heightmap
{
    private static readonly List<Heightmap> s_heightmaps = new();
    private static readonly List<Heightmap> s_tempHmaps = new();
    public int m_doLateUpdate;
    public float X, Z, Width = 64, Scale = 1;
    public int BoundsReads;
    public bool IsDistantLod
    {
        set { if (value) s_heightmaps.Remove(this); else if (!s_heightmaps.Contains(this)) s_heightmaps.Add(this); }
    }
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static List<Heightmap> GetAllHeightmaps() => s_heightmaps;
    [MethodImpl(MethodImplOptions.NoInlining)]
    public bool HaveQueuedRebuild() => m_doLateUpdate == 2;
    [MethodImpl(MethodImplOptions.NoInlining)]
    public bool IsPointInside(UnityEngine.Vector3 point, float radius)
    {
        BoundsReads++;
        float half = Width * Scale * .5f;
        return !(point.x + radius < X - half || point.x - radius > X + half || point.z + radius < Z - half || point.z - radius > Z + half);
    }
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void FindHeightmap(UnityEngine.Vector3 point, float radius, List<Heightmap> heightmaps)
    {
        foreach (Heightmap heightmap in s_heightmaps)
            if (heightmap.IsPointInside(point, radius)) heightmaps.Add(heightmap);
    }
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static bool HaveQueuedRebuild(UnityEngine.Vector3 point, float radius)
    {
        s_tempHmaps.Clear();
        FindHeightmap(point, radius, s_tempHmaps);
        foreach (Heightmap heightmap in s_tempHmaps)
            if (heightmap.HaveQueuedRebuild()) return true;
        return false;
    }
}

namespace BlastedSwimmingTarredBugFix
{
    internal static class LiquidStuckFixPlugin
    {
        internal sealed class Logger
        {
            internal void LogInfo(string message) { }
            internal void LogWarning(string message) { System.Console.WriteLine(message); }
            internal void LogError(string message) { System.Console.WriteLine(message); }
        }
        internal static readonly Logger Log = new();
    }
}
