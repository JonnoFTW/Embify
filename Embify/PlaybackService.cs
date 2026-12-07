using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Extensions;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Net;
using MediaBrowser.Controller.Playlists;
using MediaBrowser.Model.Logging;
using MediaBrowser.Model.Serialization;
using MediaBrowser.Model.Services;

namespace Embify
{
    [Route("/Embify/v1/Next", "POST"), Authenticated]
    public sealed class NextRequest : IReturn<Continuation>
    {
        public string Mode { get; set; }
        public string SeedItemId { get; set; }
        public string PlaylistId { get; set; }
        public string[] ExcludeItemIds { get; set; }
    }

    public sealed class Continuation
    {
        public string Reason { get; set; }
        public string PlaylistId { get; set; }
        public string[] ItemIds { get; set; } = Array.Empty<string>();
    }

    [Route("/Embify/v1/Map", "GET"), Authenticated]
    public sealed class MapRequest { }

    public sealed class Coordinate
    {
        public long Id { get; set; }
        public double X { get; set; }
        public double Y { get; set; }
    }

    public sealed class PlaybackService : IService, IRequiresRequest
    {
        private readonly ILibraryManager library;
        private readonly IAuthorizationContext auth;
        private readonly IUserDataManager history;
        private readonly Worker worker;
        private readonly ILogger log;
        public IRequest Request { get; set; }

        public PlaybackService(ILibraryManager library, IAuthorizationContext auth, IUserDataManager history,
            IApplicationPaths paths, IJsonSerializer json, ILogManager logs)
        {
            this.library = library;
            this.auth = auth;
            this.history = history;
            log = logs.GetLogger("Embify");
            worker = new Worker(paths, json, log);
        }

        private User Viewer => auth.GetAuthorizationInfo(Request).User ??
            throw new SecurityException("Sign in with an Emby user account.");

        public async Task<object> Post(NextRequest request)
        {
            var user = Viewer;
            var books = request.Mode == "audiobook";
            if (!books && request.Mode != "album" && request.Mode != "track")
                throw new ArgumentException("Mode must be track, album or audiobook.");
            var exclusions = request.ExcludeItemIds ?? Array.Empty<string>();
            if (exclusions.Length > 4096) throw new ArgumentException("Send at most 4096 exclusions.");
            var excluded = new HashSet<long>(exclusions.Select(ParseId));
            long id = ParseId(request.SeedItemId);
            var items = Catalog.AudioItems(library, user, books);
            var seed = items.FirstOrDefault(a => a.InternalId == id) ??
                throw new ResourceNotFoundException("Seed unavailable in this library.");
            excluded.Add(id);
            var cutoff = DateTimeOffset.UtcNow.AddDays(-7);
            bool Eligible(Audio a) => !excluded.Contains(a.InternalId) &&
                !(history.GetUserData(user, a)?.LastPlayedDate >= cutoff);

            if (books) return NextBook(seed, items, Eligible, request.PlaylistId);
            var album = request.Mode == "album";
            if (album && seed.AlbumId <= 0) return Empty("missingAlbum");
            var seeds = album ? items.Where(a => a.AlbumId == seed.AlbumId).ToArray() : new[] { seed };
            Dictionary<string, double> scores;
            try { scores = await worker.Call<Dictionary<string, double>>("rank", seeds.Select(a => a.InternalId).ToArray(), Request.CancellationToken); }
            catch (Exception e) when (!Request.CancellationToken.IsCancellationRequested &&
                (e is IOException || e is System.ComponentModel.Win32Exception))
            {
                log.Warn("Embify ranking with metadata only: {0}", e.Message);
                scores = new Dictionary<string, double>();
            }
            var artists = new HashSet<string>(seeds.SelectMany(a => a.Artists.Concat(a.AlbumArtists)), StringComparer.OrdinalIgnoreCase);
            var genres = new HashSet<string>(seeds.SelectMany(a => a.Genres), StringComparer.OrdinalIgnoreCase);
            double Score(Audio a)
            {
                bool acoustic = scores.TryGetValue(a.InternalId.ToString(), out var cosine);
                return (acoustic ? 0.8 * (1 + cosine) / 2 : 0) +
                    (a.Artists.Concat(a.AlbumArtists).Any(artists.Contains) ? 0.15 : 0) +
                    (a.Genres.Any(genres.Contains) ? 0.05 : 0);
            }
            var groups = items.Where(a => album ? a.AlbumId > 0 && a.AlbumId != seed.AlbumId : a.InternalId != id)
                .GroupBy(a => album ? a.AlbumId : a.InternalId)
                .Select(g => new { Group = g, Score = g.Average(Score) })
                .Where(g => g.Score > 0).OrderByDescending(g => g.Score).ThenBy(g => g.Group.Key);
            var winner = groups.FirstOrDefault(g => g.Group.All(Eligible));
            if (winner == null) return Empty("exhausted");
            return Result(winner.Group, winner.Group.Any(a => scores.ContainsKey(a.InternalId.ToString())) ? "similarity" : "metadata");
        }

        private Continuation NextBook(Audio seed, Audio[] items, Func<Audio, bool> eligible, string playlistId)
        {
            var user = Viewer;
            var visible = items.ToDictionary(a => a.InternalId);
            long BookId(Audio a) => a.AlbumId > 0 ? a.AlbumId : a.InternalId;
            var current = BookId(seed);
            Playlist[] playlists;
            if (!string.IsNullOrEmpty(playlistId))
            {
                var playlist = library.GetItemById(ParseId(playlistId)) as Playlist;
                if (playlist == null || !playlist.IsVisible(user))
                    throw new ResourceNotFoundException("Playlist unavailable.");
                playlists = new[] { playlist };
            }
            else
            {
                playlists = library.GetItemList(new InternalItemsQuery(user)
                {
                    Recursive = true, IncludeItemTypes = new[] { "Playlist" }
                }).OfType<Playlist>().Where(p => p.IsVisible(user)).ToArray();
            }

            // Emby expands album/folder entries to playable IDs in the playlist's saved order.
            var matches = playlists.Select(p => new
            {
                Playlist = p,
                Books = Playlist.GetPlaylistItems("Audio", new BaseItem[] { p }, user, Request.CancellationToken)
                    .Where(visible.ContainsKey).Select(id => BookId(visible[id])).ToArray()
            }).Where(p => p.Books.Contains(current)).ToArray();
            if (matches.Length == 0)
                return Empty(string.IsNullOrEmpty(playlistId) ? "missingPlaylist" : "seedNotInPlaylist");
            if (matches.Length > 1) return Empty("ambiguousPlaylist");

            var match = matches[0];
            int index = Array.IndexOf(match.Books, current);
            while (index < match.Books.Length && match.Books[index] == current) index++;
            var result = index == match.Books.Length ? Empty("playlistEnded") : NextVolume(match.Books[index]);
            result.PlaylistId = match.Playlist.InternalId.ToString();
            return result;

            Continuation NextVolume(long next)
            {
                var chapters = items.Where(a => BookId(a) == next).ToArray();
                return chapters.All(eligible) ? Result(chapters, "nextInPlaylist") : Empty("exhausted");
            }
        }

        private static long ParseId(string value) =>
            long.TryParse(value, out var id) && id > 0 ? id : throw new ArgumentException("Expected an Emby item ID.");

        private static Continuation Empty(string reason) => new Continuation { Reason = reason };
        private static Continuation Result(IEnumerable<Audio> tracks, string reason) => new Continuation
        {
            Reason = reason, ItemIds = tracks.OrderBy(a => a.ParentIndexNumber ?? 1).ThenBy(a => a.IndexNumber ?? int.MaxValue)
                .ThenBy(a => a.SortName).ThenBy(a => a.InternalId).Select(a => a.InternalId.ToString()).ToArray()
        };

        public async Task<object> Get(MapRequest request)
        {
            var items = Catalog.AudioItems(library, Viewer, false).ToDictionary(a => a.InternalId);
            var points = await worker.Call<Coordinate[]>("map", items.Keys.ToArray(), Request.CancellationToken);
            return new { Total = items.Count, Points = points.Select(p =>
            {
                var item = items[p.Id];
                return new { ItemId = p.Id.ToString(), item.Name, Artist = string.Join(", ", item.Artists),
                    item.Album, Genre = item.Genres.FirstOrDefault(), p.X, p.Y };
            }).ToArray() };
        }
    }
}
