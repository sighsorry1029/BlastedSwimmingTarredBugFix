using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using TMPro;
using UnityEngine;
using UnityEngine.Rendering;

namespace BlastedSwimmingTarredBugFix;

internal static class SessionPlayerListFontFix
{
    private const string KoreanFontResourcePath =
        "Fonts & Materials/Noto_Fallback_Fonts/Noto_Sans/NotoSansKR-Regular SDF";

    private static readonly List<FontBinding> FontBindings = new();
    private static TMP_FontAsset? _koreanFont;
    private static bool _installed;
    private static bool _missingFontWarningLogged;
    private static bool _runtimeWarningLogged;

    internal static bool TryInstall(Harmony harmony)
    {
        if (_installed || SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
        {
            return _installed;
        }

        MethodInfo? start = AccessTools.DeclaredMethod(typeof(ConnectPanel), "Start", Type.EmptyTypes);
        MethodInfo? postfix = AccessTools.DeclaredMethod(
            typeof(SessionPlayerListFontFix), nameof(AfterConnectPanelStart));
        if (start == null || postfix == null)
        {
            LiquidStuckFixPlugin.Log.LogWarning(
                "Valheim's F2 ConnectPanel contract was not found; the Korean font fix was skipped.");
            return false;
        }

        harmony.Patch(start, postfix: new HarmonyMethod(postfix));
        _installed = true;
        if (ConnectPanel.instance != null)
        {
            AfterConnectPanelStart(ConnectPanel.instance);
        }
        return true;
    }

    private static void AfterConnectPanelStart(ConnectPanel __instance)
    {
        try
        {
            // F2 clones this template, then writes filtered names directly in Update.
            // SessionPlayerListEntry belongs to a different player-list UI.
            GameObject? template = __instance.m_playerElement;
            Transform? nameTransform = template != null ? template.transform.Find("name") : null;
            TMP_Text? label = nameTransform != null ? nameTransform.GetComponent<TMP_Text>() : null;
            TMP_FontAsset? sourceFont = label != null ? label.font : null;
            if (sourceFont == null)
            {
                WarnOnce("The F2 player-list name template has no TMP font; the Korean font fix was skipped.");
                return;
            }

            TMP_FontAsset? koreanFont = GetKoreanFont();
            if (koreanFont == null || sourceFont == koreanFont)
            {
                return;
            }

            List<TMP_FontAsset>? originalFallbacks = sourceFont.fallbackFontAssetTable;
            if (originalFallbacks != null && originalFallbacks.Contains(koreanFont))
            {
                return;
            }

            // Keep the source font and existing fallback order. Dynamic Noto fonts
            // populate glyphs during rendering, so an empty lookup is not a failure.
            List<TMP_FontAsset> installedFallbacks = originalFallbacks == null
                ? new List<TMP_FontAsset>()
                : new List<TMP_FontAsset>(originalFallbacks);
            installedFallbacks.Add(koreanFont);
            FontBindings.Add(new FontBinding(sourceFont, originalFallbacks, installedFallbacks, koreanFont));
            sourceFont.fallbackFontAssetTable = installedFallbacks;
        }
        catch (Exception ex)
        {
            WarnOnce($"The F2 player-list Korean fallback could not be applied: {ex.GetBaseException().Message}");
        }
    }

    internal static void Dispose()
    {
        foreach (FontBinding binding in FontBindings)
        {
            if (binding.Source == null ||
                !ReferenceEquals(binding.Source.fallbackFontAssetTable, binding.InstalledFallbacks))
            {
                continue;
            }

            // Remove only our addition; preserve edits or a replacement table made
            // by another mod. No game-owned font, material, or atlas is destroyed.
            binding.InstalledFallbacks.Remove(binding.KoreanFont);
            if (SameFallbacks(binding.InstalledFallbacks, binding.OriginalFallbacks))
            {
                binding.Source.fallbackFontAssetTable = binding.OriginalFallbacks;
            }
        }
        FontBindings.Clear();
        _koreanFont = null;
        _installed = false;
        _missingFontWarningLogged = false;
        _runtimeWarningLogged = false;
    }

    private static bool SameFallbacks(List<TMP_FontAsset> current, List<TMP_FontAsset>? original)
    {
        if (current.Count != (original?.Count ?? 0))
        {
            return false;
        }
        for (int index = 0; index < current.Count; index++)
        {
            if (!ReferenceEquals(current[index], original![index]))
            {
                return false;
            }
        }
        return true;
    }

    private static TMP_FontAsset? GetKoreanFont()
    {
        if (_koreanFont != null)
        {
            return _koreanFont;
        }
        _koreanFont = Resources.Load<TMP_FontAsset>(KoreanFontResourcePath);
        if (_koreanFont == null)
        {
            foreach (TMP_FontAsset font in Resources.FindObjectsOfTypeAll<TMP_FontAsset>())
            {
                if (font.name == "NotoSansKR-Regular SDF")
                {
                    _koreanFont = font;
                    break;
                }
            }
        }
        if (_koreanFont == null && !_missingFontWarningLogged)
        {
            _missingFontWarningLogged = true;
            LiquidStuckFixPlugin.Log.LogWarning(
                "Valheim's Korean TMP fallback font was not found; F2 player names keep the vanilla font.");
        }
        return _koreanFont;
    }

    private static void WarnOnce(string message)
    {
        if (!_runtimeWarningLogged)
        {
            _runtimeWarningLogged = true;
            LiquidStuckFixPlugin.Log.LogWarning(message);
        }
    }

    private sealed class FontBinding
    {
        internal FontBinding(TMP_FontAsset source, List<TMP_FontAsset>? originalFallbacks,
            List<TMP_FontAsset> installedFallbacks, TMP_FontAsset koreanFont)
        {
            Source = source;
            OriginalFallbacks = originalFallbacks;
            InstalledFallbacks = installedFallbacks;
            KoreanFont = koreanFont;
        }

        internal TMP_FontAsset Source { get; }
        internal List<TMP_FontAsset>? OriginalFallbacks { get; }
        internal List<TMP_FontAsset> InstalledFallbacks { get; }
        internal TMP_FontAsset KoreanFont { get; }
    }
}
