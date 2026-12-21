using System.Reflection;
using System.Runtime.InteropServices;

namespace SAV.Security;

public enum HelloResult
{
    /// <summary>The user proved who they are to Windows.</summary>
    Verified,
    /// <summary>The user cancelled, or failed the check.</summary>
    Refused,
    /// <summary>No Windows Hello credential is set up on this machine.</summary>
    NotAvailable,
    /// <summary>The API could not be reached at all.</summary>
    Error,
}

/// <summary>
/// Optional Windows Hello gate for SAV's application lock.
///
/// <para><b>Read this before relying on it.</b> This verifies the user to
/// <i>Windows</i>; it does not encrypt anything and it does not protect the
/// Steam accounts. SAV holds no credentials, so there is nothing here for a
/// lock to protect — Steam holds them, and anyone who can run SAV can also run
/// Steam. The lock exists so a shared screen does not display your account list,
/// and that is the whole of its value. Saying otherwise would be a lie about a
/// security control, which is worse than having none.</para>
///
/// <para>Implemented against the WinRT <c>UserConsentVerifier</c> through COM
/// activation, so the project needs no WinRT projection package.</para>
/// </summary>
public static class WindowsHello
{
    private const string ClassName = "Windows.Security.Credentials.UI.UserConsentVerifier";

    /// <summary>Whether a Hello credential (PIN, face, fingerprint) is enrolled.</summary>
    public static bool IsAvailable()
    {
        try
        {
            return CheckAvailabilityAsync().GetAwaiter().GetResult() == HelloAvailability.Available;
        }
        catch (Exception ex) when (ex is COMException or PlatformNotSupportedException
                                       or TypeLoadException or EntryPointNotFoundException)
        {
            return false;
        }
    }

    public static async Task<HelloResult> RequestConsentAsync(string message)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(message);
        try
        {
            var availability = await CheckAvailabilityAsync().ConfigureAwait(false);
            if (availability != HelloAvailability.Available) return HelloResult.NotAvailable;

            var verification = await VerifyAsync(message).ConfigureAwait(false);
            return verification == HelloVerification.Verified ? HelloResult.Verified : HelloResult.Refused;
        }
        catch (Exception ex) when (ex is COMException or PlatformNotSupportedException
                                       or TypeLoadException or EntryPointNotFoundException
                                       or InvalidOperationException)
        {
            return HelloResult.Error;
        }
    }

    // ---- minimal WinRT interop -------------------------------------------

    private enum HelloAvailability
    {
        Available = 0,
        DeviceNotPresent = 1,
        NotConfiguredForUser = 2,
        DisabledByPolicy = 3,
        DeviceBusy = 4,
    }

    private enum HelloVerification
    {
        Verified = 0,
        DeviceNotPresent = 1,
        NotConfiguredForUser = 2,
        DisabledByPolicy = 3,
        DeviceBusy = 4,
        RetriesExhausted = 5,
        Canceled = 6,
    }

    private static Task<HelloAvailability> CheckAvailabilityAsync() =>
        InvokeAsync<HelloAvailability>("CheckAvailabilityAsync", null);

    private static Task<HelloVerification> VerifyAsync(string message) =>
        InvokeAsync<HelloVerification>("RequestVerificationAsync", message);

    /// <summary>
    /// Activates the WinRT type by name and awaits its IAsyncOperation via
    /// reflection. Kept deliberately small: this is the only place in the whole
    /// codebase that touches WinRT, and it is isolated so a failure here can
    /// never affect switching.
    /// </summary>
    private static async Task<T> InvokeAsync<T>(string methodName, string? argument) where T : struct
    {
        var type = Type.GetType($"{ClassName}, Windows, ContentType=WindowsRuntime")
                   ?? throw new PlatformNotSupportedException("Windows Hello types are unavailable.");

        var method = argument is null
            ? type.GetMethod(methodName, Type.EmptyTypes)
            : type.GetMethod(methodName, [typeof(string)]);
        if (method is null) throw new PlatformNotSupportedException($"{methodName} is unavailable.");

        var operation = argument is null
            ? method.Invoke(null, null)
            : method.Invoke(null, [argument]);
        if (operation is null) throw new InvalidOperationException($"{methodName} returned nothing.");

        // IAsyncOperation<T> -> Task<T>
        var asTaskMethods = typeof(System.WindowsRuntimeSystemExtensions)
            .GetMethods()
            .Where(m => m.Name == "AsTask" && m.IsGenericMethod && m.GetParameters().Length == 1)
            .ToList();

        foreach (var candidate in asTaskMethods)
        {
            try
            {
                var closed = candidate.MakeGenericMethod(typeof(T));
                if (closed.Invoke(null, [operation]) is Task<T> task)
                    return await task.ConfigureAwait(false);
            }
            catch (ArgumentException) { /* wrong overload; try the next */ }
            catch (TargetInvocationException) { /* wrong overload; try the next */ }
        }

        throw new PlatformNotSupportedException("Could not await the Windows Hello operation.");
    }
}
