using System;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace DevOpsToolsInstaller.Helpers;

/// <summary>
/// Registry-level access to persisted User / System environment variables.
///
/// <see cref="Environment.SetEnvironmentVariable(string, string, EnvironmentVariableTarget)"/>
/// always writes REG_SZ, and the matching getter expands <c>%VAR%</c> references.
/// Round-tripping PATH through them therefore bakes entries such as
/// <c>%USERPROFILE%\go\bin</c> into fixed paths — and any reference left
/// unexpanded stops resolving altogether. This store reads the raw value and
/// writes it back as REG_EXPAND_SZ whenever it needs expansion.
/// </summary>
public static class UserEnvironmentStore
{
    private const string UserKeyPath = "Environment";
    private const string MachineKeyPath = @"SYSTEM\CurrentControlSet\Control\Session Manager\Environment";

    private const int HwndBroadcast = 0xFFFF;
    private const uint WmSettingChange = 0x001A;
    private const uint SmtoAbortIfHung = 0x0002;

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessageTimeout(
        IntPtr hWnd, uint msg, UIntPtr wParam, string lParam,
        uint fuFlags, uint uTimeout, out UIntPtr lpdwResult);

    /// <summary>
    /// Reads a variable without expanding <c>%VAR%</c> references. Returns null
    /// when it is not defined. Registry failures propagate on purpose: treating
    /// an unreadable PATH as empty would let the next save wipe it.
    /// </summary>
    public static string? ReadRaw(string name, EnvironmentVariableTarget target = EnvironmentVariableTarget.User)
    {
        using var key = OpenKey(target, writable: false);
        return key?.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames)?.ToString();
    }

    /// <summary>
    /// Writes (or, for a null value, deletes) a variable and tells running
    /// applications to reload their environment. Expandable values keep their
    /// REG_EXPAND_SZ type.
    /// </summary>
    public static void Write(string name, string? value, EnvironmentVariableTarget target = EnvironmentVariableTarget.User)
    {
        using (var key = OpenKey(target, writable: true)
               ?? throw new InvalidOperationException($"The {target} environment registry key could not be opened."))
        {
            if (value is null)
            {
                key.DeleteValue(name, throwOnMissingValue: false);
            }
            else
            {
                var expandable = value.Contains('%') ||
                    (key.GetValue(name) is not null && key.GetValueKind(name) == RegistryValueKind.ExpandString);
                key.SetValue(name, value, expandable ? RegistryValueKind.ExpandString : RegistryValueKind.String);
            }
        }

        BroadcastChange();
    }

    /// <summary>All variable names defined for the target.</summary>
    public static string[] GetNames(EnvironmentVariableTarget target = EnvironmentVariableTarget.User)
    {
        using var key = OpenKey(target, writable: false);
        return key?.GetValueNames() ?? Array.Empty<string>();
    }

    /// <summary>
    /// Canonical form of a PATH entry for comparisons: variables expanded,
    /// surrounding quotes and trailing separators removed.
    /// </summary>
    public static string NormalizePathEntry(string entry)
        => Environment.ExpandEnvironmentVariables(entry.Trim().Trim('"')).TrimEnd('\\', '/');

    /// <summary>Broadcasts WM_SETTINGCHANGE so shells and apps reload the environment.</summary>
    public static void BroadcastChange()
    {
        try
        {
            SendMessageTimeout(
                new IntPtr(HwndBroadcast), WmSettingChange, UIntPtr.Zero,
                "Environment", SmtoAbortIfHung, 1000, out _);
        }
        catch
        {
            // Best effort — new processes pick the value up regardless.
        }
    }

    private static RegistryKey? OpenKey(EnvironmentVariableTarget target, bool writable) => target switch
    {
        EnvironmentVariableTarget.User => writable
            ? Registry.CurrentUser.CreateSubKey(UserKeyPath, writable: true)
            : Registry.CurrentUser.OpenSubKey(UserKeyPath),
        EnvironmentVariableTarget.Machine => Registry.LocalMachine.OpenSubKey(MachineKeyPath, writable),
        _ => throw new ArgumentOutOfRangeException(nameof(target))
    };
}
