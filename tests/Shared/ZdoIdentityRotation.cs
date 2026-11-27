using System;
using System.Runtime.InteropServices;

// ZDO's static initializer in 1.0.30+ reads Quaternion.identity.eulerAngles.
internal static class ZdoIdentityRotation
{
    [StructLayout(LayoutKind.Sequential)] private struct Rotation { public float X, Y, Z, W; }
    [StructLayout(LayoutKind.Sequential)] private struct Angles { public float X, Y, Z; }
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void EulerCall(ref Rotation input, out Angles output);
    private static readonly EulerCall Callback = IdentityEuler;
    private static bool unexpectedRotation;

    internal static void Register(Action<string, IntPtr> register) =>
        register("UnityEngine.Quaternion::Internal_ToEulerRad_Injected", Marshal.GetFunctionPointerForDelegate(Callback));

    private static void IdentityEuler(ref Rotation input, out Angles output)
    {
        if (input.X != 0f || input.Y != 0f || input.Z != 0f || input.W != 1f) unexpectedRotation = true;
        output = default;
    }

    internal static void Verify()
    {
        if (unexpectedRotation) throw new InvalidOperationException("The fixture only supports the ZDO identity rotation.");
    }
}
