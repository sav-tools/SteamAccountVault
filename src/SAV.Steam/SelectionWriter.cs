using Microsoft.Win32;
using SAV.Core;

namespace SAV.Steam;

/// <summary>The two values SAV writes, so the rules below can be tested without the registry.</summary>
internal interface ISelectionValues : IDisposable
{
    object? Get(string name);
    void SetString(string name, string value);
    void SetNumber(string name, int value);
    void Delete(string name);
}

internal sealed class RegistrySelectionValues(RegistryKey key) : ISelectionValues
{
    public object? Get(string name) => key.GetValue(name);
    public void SetString(string name, string value) => key.SetValue(name, value, RegistryValueKind.String);
    public void SetNumber(string name, int value) => key.SetValue(name, value, RegistryValueKind.DWord);
    public void Delete(string name) => key.DeleteValue(name, throwOnMissingValue: false);
    public void Dispose() => key.Dispose();
}

/// <summary>
/// Writes and restores Steam's account selection: an account <b>name</b> and
/// a flag, never a secret. <paramref name="open"/> returns null when Steam's
/// key is not there.
/// </summary>
internal sealed class SelectionWriter(Func<ISelectionValues?> open)
{
    internal const string NameValue = "AutoLoginUser";
    internal const string RememberValue = "RememberPassword";

    public SteamSelection Select(string accountName)
    {
        using var values = Open();
        var previous = Read(values);
        try
        {
            values.SetString(NameValue, accountName);
            values.SetNumber(RememberValue, 1);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
        {
            throw new SelectionWriteException(PutBack(previous), ex);
        }
        return previous;
    }

    /// <summary>
    /// Undoes a write that did not finish. What the key HOLDS afterwards is the
    /// answer, not whether a call threw: if that cannot be read, the previous
    /// selection is not claimed to be there.
    /// </summary>
    private SelectionRollback PutBack(SteamSelection previous)
    {
        if (Holds(previous)) return SelectionRollback.NotNeeded;
        try { Restore(previous); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { }
        return Holds(previous) ? SelectionRollback.Restored : SelectionRollback.Failed;
    }

    private bool Holds(SteamSelection expected)
    {
        try
        {
            using var values = Open();
            return Read(values) == expected;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return false;
        }
    }

    public void Restore(SteamSelection previous)
    {
        // Never "restore" state that was never captured: writing an empty
        // AutoLoginUser would destroy a selection SAV had not touched.
        if (!previous.Captured) return;

        using var values = Open();
        if (previous.AutoLoginUser is null) values.Delete(NameValue);
        else values.SetString(NameValue, previous.AutoLoginUser);

        if (previous.RememberPassword is null) values.Delete(RememberValue);
        else values.SetNumber(RememberValue, previous.RememberPassword.Value);
    }

    private ISelectionValues Open() =>
        open() ?? throw new InvalidOperationException("Steam's user registry key is not present.");

    // Both values, before either is changed, so a failure can put back
    // exactly what was there, including "nothing was there".
    private static SteamSelection Read(ISelectionValues values) => new()
    {
        Captured = true,
        AutoLoginUser = values.Get(NameValue) as string,
        RememberPassword = values.Get(RememberValue) is int flag ? flag : null,
    };
}
