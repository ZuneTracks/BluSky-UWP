using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Threading;
using System.Threading.Tasks;
using Windows.Foundation;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Data;

namespace UniSky.ViewModels;

/// <summary>
/// A cursor-paged list for ListViews. Pages are fetched off the UI thread, then turned into
/// viewmodels on it, since viewmodels capture the current synchronisation context.
/// </summary>
public sealed class PagedItemCollection : ObservableCollection<object>, ISupportIncrementalLoading
{
    private readonly SemaphoreSlim semaphore = new(1, 1);
    private readonly CoreDispatcher dispatcher = Window.Current.Dispatcher;
    private readonly ViewModelBase owner;
    private readonly Func<string, int, Task<(IEnumerable<object> Items, string Cursor)>> fetch;
    private readonly Func<object, object> map;
    private string cursor;

    /// <param name="fetch">Gets a page given a cursor and a limit.</param>
    /// <param name="map">Turns a fetched item into a viewmodel, or <see langword="null"/> to skip it.</param>
    public PagedItemCollection(ViewModelBase owner,
                               Func<string, int, Task<(IEnumerable<object> Items, string Cursor)>> fetch,
                               Func<object, object> map)
    {
        this.owner = owner;
        this.fetch = fetch;
        this.map = map;
    }

    public bool HasMoreItems { get; private set; } = true;

    /// <summary>
    /// Raised on the UI thread after each page, so owners can show an empty state.
    /// </summary>
    public event EventHandler PageLoaded;

    public IAsyncOperation<LoadMoreItemsResult> LoadMoreItemsAsync(uint count)
        => Task.Run(async () =>
        {
            await semaphore.WaitAsync();
            try
            {
                return await LoadMoreAsync((int)count);
            }
            finally
            {
                semaphore.Release();
            }
        }).AsAsyncOperation();

    private async Task<LoadMoreItemsResult> LoadMoreAsync(int count)
    {
        if (!HasMoreItems)
            return new LoadMoreItemsResult();

        owner.Error = null;
        using var loading = owner.GetLoadingContext();
        try
        {
            var (items, next) = await fetch(cursor, Math.Clamp(count, 10, 100))
                .ConfigureAwait(false);
            var fetched = new List<object>(items ?? []);

            cursor = next;
            if (fetched.Count == 0 || string.IsNullOrWhiteSpace(cursor))
                HasMoreItems = false;

            await dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
            {
                foreach (var item in fetched)
                {
                    if (map(item) is { } viewModel)
                        Add(viewModel);
                }

                PageLoaded?.Invoke(this, EventArgs.Empty);
            });

            return new LoadMoreItemsResult { Count = (uint)fetched.Count };
        }
        catch (Exception ex)
        {
            HasMoreItems = false;
            owner.Error = new Error.ExceptionViewModel(ex);
            await dispatcher.RunAsync(CoreDispatcherPriority.Normal, () => PageLoaded?.Invoke(this, EventArgs.Empty));
            return new LoadMoreItemsResult();
        }
    }
}
