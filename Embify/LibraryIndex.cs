using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Plugins;
using MediaBrowser.Model.Logging;
using MediaBrowser.Model.Serialization;

namespace Embify
{
    internal static class Catalog
    {
        internal static Audio[] AudioItems(ILibraryManager library, User user, bool books)
        {
            var query = user == null ? new InternalItemsQuery() : new InternalItemsQuery(user);
            query.Recursive = true;
            query.IncludeItemTypes = new[] { "Audio" };
            query.CollectionTypes = new[] { books ? "audiobooks" : "music" };
            query.IsVirtualItem = false;
            if (user != null)
                return library.GetUserRootFolder().GetItemList(query).OfType<Audio>()
                    .Where(a => a.IsVisible(user)).ToArray();

            // A global query without a user can ignore CollectionTypes. Scope the scan to each library.
            return library.GetVirtualFolders()
                .Where(f => f.CollectionType == query.CollectionTypes[0])
                .Select(f => library.GetItemById(f.ItemId)).OfType<Folder>()
                .SelectMany(folder => folder.GetItemList(new InternalItemsQuery
                {
                    Recursive = true, IncludeItemTypes = new[] { "Audio" }, IsVirtualItem = false
                }))
                .OfType<Audio>().GroupBy(a => a.InternalId).Select(group => group.First()).ToArray();
        }
    }

    internal sealed class Worker
    {
        internal string DirectoryPath { get; }
        private readonly IJsonSerializer json;
        private readonly ILogger log;
        internal Worker(IApplicationPaths paths, IJsonSerializer json, ILogger log)
        {
            DirectoryPath = Path.Combine(paths.DataPath, "embify");
            this.json = json;
            this.log = log;
        }

        internal async Task<T> Call<T>(string operation, object input, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var binary = Environment.OSVersion.Platform == PlatformID.Win32NT ? "Embify.Worker.exe" : "Embify.Worker";
            var start = new ProcessStartInfo(Path.Combine(DirectoryPath, "worker", binary), operation)
            {
                WorkingDirectory = DirectoryPath, UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
            };
            using (var process = new Process { StartInfo = start })
            {
                process.ErrorDataReceived += (s, e) => { if (e.Data != null) log.Warn("Embify worker: {0}", e.Data); };
                process.Start();
                using (token.Register(() => { try { if (!process.HasExited) process.Kill(); } catch (InvalidOperationException) { } }))
                {
                    process.BeginErrorReadLine();
                    var output = process.StandardOutput.ReadToEndAsync();
                    await process.StandardInput.WriteAsync(json.SerializeToString(input)).ConfigureAwait(false);
                    process.StandardInput.Close();
                    var result = await output.ConfigureAwait(false);
                    process.WaitForExit();
                    token.ThrowIfCancellationRequested();
                    if (process.ExitCode != 0) throw new IOException("Embify worker failed. See the server log.");
                    return json.DeserializeFromString<T>(result);
                }
            }
        }
    }

    public sealed class LibraryIndex : IServerEntryPoint
    {
        private readonly ILibraryManager library;
        private readonly Worker worker;
        private readonly ILogger log;
        private readonly AutoResetEvent changed = new AutoResetEvent(true);
        private readonly CancellationTokenSource stop = new CancellationTokenSource();
        private Task loop;

        public LibraryIndex(ILibraryManager library, IApplicationPaths paths, IJsonSerializer json, ILogManager logs)
        {
            this.library = library;
            log = logs.GetLogger("Embify");
            worker = new Worker(paths, json, log);
        }

        public void Run()
        {
            library.ItemAdded += OnChange;
            library.ItemUpdated += OnChange;
            library.ItemRemoved += OnChange;
            loop = Task.Run((Action)Scan);
        }

        private void OnChange(object sender, ItemChangeEventArgs e)
        {
            if (e.Item is Audio) changed.Set();
        }

        private void Scan()
        {
            var token = stop.Token;
            var handles = new[] { token.WaitHandle, changed };
            while (WaitHandle.WaitAny(handles, TimeSpan.FromHours(6)) != 0)
            {
                if (token.WaitHandle.WaitOne(TimeSpan.FromSeconds(5))) break;
                try
                {
                    var tracks = Catalog.AudioItems(library, null, false)
                        .Where(a => !string.IsNullOrEmpty(a.Path) && Path.IsPathRooted(a.Path))
                        .Select(a => new { Id = a.InternalId, a.Path, Seconds = TimeSpan.FromTicks(a.RunTimeTicks ?? 0).TotalSeconds });
                    worker.Call<object>("index", tracks.ToArray(), token).GetAwaiter().GetResult();
                }
                catch (Exception e) when (!token.IsCancellationRequested) { log.ErrorException("Embify indexing failed", e); }
                catch (Exception) when (token.IsCancellationRequested) { break; }
            }
        }

        public void Dispose()
        {
            library.ItemAdded -= OnChange;
            library.ItemUpdated -= OnChange;
            library.ItemRemoved -= OnChange;
            stop.Cancel();
            loop?.GetAwaiter().GetResult();
            stop.Dispose();
            changed.Dispose();
        }
    }
}
