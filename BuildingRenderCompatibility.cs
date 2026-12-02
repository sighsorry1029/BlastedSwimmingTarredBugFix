using System;
using System.Collections.Generic;
using UnityEngine;

namespace BlastedSwimmingTarredBugFix;

/// <summary>Optional main-thread integration for components on static building roots.</summary>
public static class BuildingRenderCompatibility
{
    private static readonly Dictionary<Type, int> Modifiers = new();
    internal static int Revision { get; private set; }

    /// <summary>
    /// Register your exact component type for the lifetime of the integration. Instances must
    /// tolerate hidden source renderers, leave their visibility under Blasted's control, and
    /// notify before changing material slots in their own hierarchy. Other selection rules apply.
    /// Dispose the registration when the integration stops. All calls run on Unity's main thread.
    /// </summary>
    public static IDisposable RegisterMaterialModifier(Type componentType)
    {
        if (componentType == null) throw new ArgumentNullException(nameof(componentType));
        if (!componentType.IsSubclassOf(typeof(MonoBehaviour)) || componentType.IsAbstract || componentType.ContainsGenericParameters)
            throw new ArgumentException("Expected a concrete MonoBehaviour type.", nameof(componentType));
        Modifiers.TryGetValue(componentType, out int count);
        Modifiers[componentType] = count + 1;
        if (count == 0)
        {
            try { Changed(componentType); }
            catch
            {
                // A provider that never receives a token cannot notify us or unregister.
                Modifiers.Remove(componentType);
                unchecked { Revision++; }
                throw;
            }
        }
        return new Registration(componentType);
    }

    /// <summary>
    /// Call synchronously before replacing or restoring shared material slots, or releasing
    /// material instances they used. Pass the registered component that owns the affected subtree.
    /// Complete the writes before yielding or rendering. Source materials stay owned by the caller.
    /// </summary>
    public static void BeforeMaterialsChange(Component owner)
    {
        if (!owner || !IsRegistered(owner.GetType())) return;
        try { BuildingBatchRenderer.MaterialsChanging(owner); }
        catch (Exception ex)
        {
            BuildingBatchRenderer.FailMaterialTransition(ex);
            throw;
        }
    }

    internal static bool IsRegistered(Type type) => Modifiers.ContainsKey(type);

    private static void Changed(Type type)
    {
        unchecked { Revision++; }
        BuildingBatchRenderer.MaterialModifierRegistrationChanged(type);
    }

    private sealed class Registration(Type type) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            int count = Modifiers[type];
            if (count > 1) Modifiers[type] = count - 1;
            else
            {
                Modifiers.Remove(type);
                try { Changed(type); }
                catch (Exception ex)
                {
                    // If discovery failed midway we cannot prove which proxies are still using
                    // this provider's materials. Restore the current rendering session.
                    BuildingBatchRenderer.FailMaterialTransition(ex);
                    throw;
                }
            }
        }
    }
}
