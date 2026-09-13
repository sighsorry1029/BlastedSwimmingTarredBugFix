using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using TMPro;
using UnityEngine;
using UnityEngine.Rendering;
using Valheim.UI;

namespace BlastedSwimmingTarredBugFix;

internal static class SessionPlayerListFontFix
{
    private const string KoreanFontResourcePath =
        "Fonts & Materials/Noto_Fallback_Fonts/Noto_Sans/NotoSansKR-Regular SDF";

    private static readonly List<FontBinding> FontBindings = new();
    private static FieldInfo? _characterNameTextField;
    private static TMP_FontAsset? _koreanFont;
    private static bool _installed;
    private static bool _koreanFontLookupAttempted;
    private static bool _missingFontWarningLogged;
    private static bool _runtimeWarningLogged;

    internal static bool TryInstall(Harmony harmony)
    {
        if (_installed || SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
        {
            return _installed;
        }

        MethodInfo? characterNameSetter = AccessTools.PropertySetter(
            typeof(SessionPlayerListEntry),
            nameof(SessionPlayerListEntry.CharacterName));
        _characterNameTextField = AccessTools.Field(
            typeof(SessionPlayerListEntry),
            "_characterNameText");
        MethodInfo? prefix = AccessTools.Method(
            typeof(SessionPlayerListFontFix),
            nameof(BeforeCharacterNameSet));
        if (characterNameSetter == null ||
            _characterNameTextField == null ||
            prefix == null)
        {
            LiquidStuckFixPlugin.Log.LogWarning(
                "Valheim's F2 player-list name contract was not found; the Korean font fix was skipped.");
            return false;
        }

        harmony.Patch(characterNameSetter, prefix: new HarmonyMethod(prefix));
        _installed = true;
        return true;
    }

    internal static void Dispose()
    {
        try
        {
            RestoreActiveLabels();
            foreach (FontBinding binding in FontBindings)
            {
                if (binding.Copy != null)
                {
                    UnityEngine.Object.Destroy(binding.Copy);
                }
            }
        }
        catch (Exception ex)
        {
            LiquidStuckFixPlugin.Log.LogWarning(
                $"F2 player-list font cleanup did not complete: {ex.GetBaseException().Message}");
        }
        finally
        {
            FontBindings.Clear();
            _characterNameTextField = null;
            _koreanFont = null;
            _installed = false;
            _koreanFontLookupAttempted = false;
            _missingFontWarningLogged = false;
            _runtimeWarningLogged = false;
        }
    }

    private static void BeforeCharacterNameSet(
        SessionPlayerListEntry __instance,
        string value)
    {
        if (!ContainsHangul(value))
        {
            return;
        }

        try
        {
            TMP_Text? label = GetCharacterNameText(__instance);
            TMP_FontAsset? sourceFont = label?.font;
            if (label == null ||
                sourceFont == null ||
                CanRenderHangul(sourceFont, value))
            {
                return;
            }

            TMP_FontAsset? koreanFont = GetKoreanFont();
            if (koreanFont == null || !CanRenderHangul(koreanFont, value))
            {
                return;
            }

            label.font = GetOrCreateFontCopy(sourceFont, koreanFont);
        }
        catch (Exception ex)
        {
            if (_runtimeWarningLogged)
            {
                return;
            }

            _runtimeWarningLogged = true;
            LiquidStuckFixPlugin.Log.LogWarning(
                $"The F2 player-list Korean font could not be applied safely: {ex.GetBaseException().Message}");
        }
    }

    private static TMP_Text? GetCharacterNameText(SessionPlayerListEntry entry)
    {
        return _characterNameTextField?.GetValue(entry) as TMP_Text;
    }

    private static TMP_FontAsset? GetKoreanFont()
    {
        if (_koreanFont != null)
        {
            return _koreanFont;
        }
        if (_koreanFontLookupAttempted)
        {
            return null;
        }

        _koreanFontLookupAttempted = true;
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

    private static TMP_FontAsset GetOrCreateFontCopy(
        TMP_FontAsset sourceFont,
        TMP_FontAsset koreanFont)
    {
        PruneDestroyedBindings();
        foreach (FontBinding binding in FontBindings)
        {
            if (ReferenceEquals(binding.Source, sourceFont) ||
                ReferenceEquals(binding.Copy, sourceFont))
            {
                return binding.Copy;
            }
        }

        TMP_FontAsset copy = UnityEngine.Object.Instantiate(sourceFont);
        copy.name = sourceFont.name + " (F2 Korean Fallback)";
        copy.hideFlags = HideFlags.HideAndDontSave;
        List<TMP_FontAsset> fallbacks = sourceFont.fallbackFontAssetTable == null
            ? new List<TMP_FontAsset>()
            : new List<TMP_FontAsset>(sourceFont.fallbackFontAssetTable);
        if (!fallbacks.Contains(koreanFont))
        {
            fallbacks.Add(koreanFont);
        }
        copy.fallbackFontAssetTable = fallbacks;
        FontBindings.Add(new FontBinding(sourceFont, copy));
        return copy;
    }

    private static void PruneDestroyedBindings()
    {
        for (int index = FontBindings.Count - 1; index >= 0; index--)
        {
            FontBinding binding = FontBindings[index];
            if (binding.Source != null && binding.Copy != null)
            {
                continue;
            }

            if (binding.Copy != null)
            {
                UnityEngine.Object.Destroy(binding.Copy);
            }
            FontBindings.RemoveAt(index);
        }
    }

    private static void RestoreActiveLabels()
    {
        if (_characterNameTextField == null || FontBindings.Count == 0)
        {
            return;
        }

        foreach (SessionPlayerListEntry entry in
                 Resources.FindObjectsOfTypeAll<SessionPlayerListEntry>())
        {
            TMP_Text? label = GetCharacterNameText(entry);
            if (label == null)
            {
                continue;
            }

            foreach (FontBinding binding in FontBindings)
            {
                if (ReferenceEquals(label.font, binding.Copy) && binding.Source != null)
                {
                    label.font = binding.Source;
                    break;
                }
            }
        }
    }

    private static bool ContainsHangul(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return false;
        }

        foreach (char character in value)
        {
            if (IsHangul(character))
            {
                return true;
            }
        }
        return false;
    }

    private static bool CanRenderHangul(TMP_FontAsset font, string value)
    {
        foreach (char character in value)
        {
            if (IsHangul(character) &&
                !font.HasCharacter(character, searchFallbacks: true, tryAddCharacter: false))
            {
                return false;
            }
        }
        return true;
    }

    private static bool IsHangul(char character)
    {
        return character is >= '\u1100' and <= '\u11FF' or
            >= '\u3130' and <= '\u318F' or
            >= '\uA960' and <= '\uA97F' or
            >= '\uAC00' and <= '\uD7A3' or
            >= '\uD7B0' and <= '\uD7FF';
    }

    private sealed class FontBinding
    {
        internal FontBinding(TMP_FontAsset source, TMP_FontAsset copy)
        {
            Source = source;
            Copy = copy;
        }

        internal TMP_FontAsset Source { get; }
        internal TMP_FontAsset Copy { get; }
    }
}
