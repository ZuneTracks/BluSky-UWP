using System;
using System.Threading;
using System.Threading.Tasks;
using Windows.Storage;

namespace UniSky.Helpers;

public static class DiagnosticLog
{
    private const string FileName = "unisky-diagnostics.log";
    private static readonly SemaphoreSlim writeSemaphore = new(1, 1);

    /// <summary>The last error hit while writing the log, if any.</summary>
    public static string LastWriteError { get; private set; }

    public static Task WriteAsync(string message)
        => WriteCoreAsync("INFO", message, null);

    public static Task WriteExceptionAsync(string operation, Exception exception)
        => WriteCoreAsync("ERROR", operation, exception);

    public static async Task<string> ReadAsync()
    {
        await writeSemaphore.WaitAsync().ConfigureAwait(false);
        try
        {
            if (await ApplicationData.Current.LocalFolder.TryGetItemAsync(FileName).AsTask().ConfigureAwait(false) is not StorageFile file)
                return string.Empty;

            return await FileIO.ReadTextAsync(file).AsTask().ConfigureAwait(false);
        }
        finally
        {
            writeSemaphore.Release();
        }
    }

    public static async Task ClearAsync()
    {
        await writeSemaphore.WaitAsync().ConfigureAwait(false);
        try
        {
            if (await ApplicationData.Current.LocalFolder.TryGetItemAsync(FileName).AsTask().ConfigureAwait(false) is StorageFile file)
                await file.DeleteAsync().AsTask().ConfigureAwait(false);
        }
        finally
        {
            writeSemaphore.Release();
        }
    }

    private static async Task WriteCoreAsync(string level, string message, Exception exception)
    {
        var lockTaken = false;
        try
        {
            await writeSemaphore.WaitAsync().ConfigureAwait(false);
            lockTaken = true;
            var file = await ApplicationData.Current.LocalFolder
                .CreateFileAsync(FileName, CreationCollisionOption.OpenIfExists)
                .AsTask()
                .ConfigureAwait(false);
            var entry = $"{DateTimeOffset.Now:O} [{level}] {message}";
            if (exception is not null)
                entry += Environment.NewLine + exception;

            await FileIO.AppendTextAsync(file, entry + Environment.NewLine).AsTask().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            // Diagnostics must never cause a second application failure.
            LastWriteError = $"{DateTimeOffset.Now:O} {ex.GetType().Name}: {ex.Message}";
        }
        finally
        {
            if (lockTaken)
                writeSemaphore.Release();
        }
    }
}
