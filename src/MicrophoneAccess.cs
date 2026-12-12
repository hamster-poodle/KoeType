using System;
using System.ComponentModel;
using System.IO;
using System.Security;
using Microsoft.Win32;

namespace KoeType;

// Tag denials at the device boundary. A file, model or scratch directory can also
// fail with E_ACCESSDENIED, but opening microphone settings won't help with those.
internal sealed class MicrophoneAccessDeniedException(Exception? cause = null)
    : InvalidOperationException(MicrophoneAccess.Advice, cause);

internal static class MicrophoneAccess
{
    internal const string Advice = "マイクを開けません。Windows の「サウンド」で既定の入力を、プライバシー設定でマイクへのアクセスを確認してください。";

    // The desktop can see an IOException or a partial transcript around a device
    // error. Never infer a microphone problem from an untagged access error there.
    internal static bool WasDenied(Exception? failure)
    {
        for (; failure != null; failure = failure.InnerException)
            if (failure is MicrophoneAccessDeniedException) return true;
        return false;
    }

    internal static bool IsDeviceDenial(Exception? error)
    {
        for (; error != null; error = error.InnerException)
            if (error is UnauthorizedAccessException or Win32Exception { NativeErrorCode: 5 } ||
                error.HResult == unchecked((int)0x80070005)) return true;
        return false;
    }

    // Some drivers deliver silence instead of an access error. Only an explicit
    // device-wide or desktop-app denial is conclusive; otherwise try WASAPI.
    internal static bool BlockedInSettings()
    {
        const string microphone = @"SOFTWARE\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\microphone";
        return Denied(Registry.LocalMachine, microphone) || Denied(Registry.CurrentUser, microphone + @"\NonPackaged");
    }

    private static bool Denied(RegistryKey hive, string path)
    {
        try
        {
            using var key = hive.OpenSubKey(path, writable: false);
            return string.Equals(key?.GetValue("Value") as string, "Deny", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or SecurityException or IOException)
        {
            return false;
        }
    }
}
