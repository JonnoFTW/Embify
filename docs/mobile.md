# Implement the Android player

Build the app in its own repository. Emby supplies authentication, browsing, artwork, stream negotiation and playback history. Embify answers one question at the tail of a queue: which playable IDs should follow? Phone and Android Auto should share one player and queue coordinator.

## HTTP contract

Import [openapi.json](openapi.json) for the two plugin operations. Resolve the server's Emby API base once, retaining any reverse-proxy prefix, for example `https://media.example/emby`. All paths below are relative to that base. Keep item IDs as strings and namespace stored IDs by server and user. Use JSON requests and responses. Use a signed-in user's token, kept in private device storage. Include the normal Emby client/device authorization header and `X-Emby-Token` on authenticated requests. [Emby authentication](https://dev.emby.media/doc/restapi/User-Authentication.html)

Authenticate with `POST /Users/AuthenticateByName`, persist the returned server, user ID and access token, then browse the user's libraries with `GET /Users/{UserId}/Items`. Save the playback mode and any playlist ID at the moment the user starts playback. Selecting an album sets album mode. Selecting a playlist of songs or an individual song sets track mode. Selecting a book sets audiobook mode. An audio file's MIME type alone cannot distinguish those intents. [Emby library browsing](https://dev.emby.media/doc/restapi/Browsing-the-Library.html)

### Request the next unit

```http
POST /emby/Embify/v1/Next HTTP/1.1
Content-Type: application/json
Accept: application/json
X-Emby-Token: <user access token>
X-Emby-Authorization: MediaBrowser Client="Embify Android", Device="Phone", DeviceId="<installation id>", Version="1.0"

{"Mode":"album","SeedItemId":"218","ExcludeItemIds":["201","217","218"]}
```

```json
{"Reason":"similarity","ItemIds":["404","405","406"]}
```

| Mode | Seed | Append on success |
| --- | --- | --- |
| track | Final playable track of the current queue | One similar track |
| album | A track of the final album | Tracks of one other album in disc/track order |
| audiobook | A playable file of the final book, plus PlaylistId when known | Files of the next book in that playlist, in disc/track order |

For audiobook mode, `PlaylistId` is optional. With playlist playback, pass the active Emby playlist ID. For a book opened directly from the library, omit it. The server searches playlists visible to the signed-in user and matches the book by album ID, including any of its chapter files. Once a single match is found, replies include `PlaylistId`; persist it with the queue and pass it on subsequent requests. If multiple playlists contain the book, choose one on the phone and retry with that ID. The server follows the saved playlist order and returns the complete next book in disc/track order, skipping entries outside the visible Audiobooks catalog. A repeated book uses its first occurrence. An unavailable or inaccessible explicit playlist returns 404.

```json
{"Mode":"audiobook","SeedItemId":"218","PlaylistId":"701","ExcludeItemIds":["218"]}
```

```json
{"Reason":"nextInPlaylist","PlaylistId":"701","ItemIds":["404","405"]}
```

Send queued IDs and recently consumed local IDs as exclusions (up to 4,096). The server also checks seven days of that user's Emby play history at request time. An album or book with an excluded or recently played file is ineligible as a whole. A request never marks the recommendations as played. Resolve returned IDs through the user's Emby library, then negotiate the audio stream with `POST /Items/{Id}/PlaybackInfo` using the device's playable codecs, containers and bandwidth. Honor the returned media source, play session and direct-stream or transcoding path. Keep URLs ephemeral. [Emby PlaybackInfo](https://dev.emby.media/reference/RestAPI/MediaInfoService/postItemsByIdPlaybackinfo.html)

| Reason | Client behavior |
| --- | --- |
| similarity, metadata, nextInPlaylist | Append the ordered ItemIds exactly once. Metadata is available during index warm-up when there is an artist or genre match. |
| exhausted | End autoplay. The eligible pool is empty. |
| missingAlbum, missingPlaylist, playlistEnded, seedNotInPlaylist | End autoplay for this queue. The user can choose another title or playlist. |
| ambiguousPlaylist | Ask the user which playlist to follow, then retry with its PlaylistId. |

An empty result is HTTP 200 with an empty array. Handle unknown future reason strings using the presence of IDs. On 400, correct the request. On 401/403, refresh login or surface the access issue on the phone. On 404 the seed may have disappeared, become inaccessible, belong to another library type, or the plugin may be absent. Continue normal explicit playback. On timeout or 5xx, keep existing items and retry with bounded backoff while the queue still needs a continuation. Error bodies can be plain text.

### Playback lifecycle

1. When the final queued item is approaching its end and autoplay is enabled, start one request for the current queue revision, mode and tail ID. Start on final completion if prefetch was unavailable. Suppress during repeat-one, repeat-all, user stop and manual queue replacement.
2. On success, verify the same server, user, playlist context, queue revision and tail are still active. Discard stale responses after edits, stop or sign-out. Atomically append the complete ordered unit to the player timeline. A retry computes a fresh recommendation. Deduplicate against the current queue before committing. Keep prefetch bounded to one unit so appending it does not trigger endless immediate prefetch.
3. Send Emby's standard `POST /Sessions/Playing` on actual start, `/Sessions/Playing/Progress` during playback and after seek/pause/resume, and `/Sessions/Playing/Stopped` with final position when leaving the item. Carry ItemId, MediaSourceId and PlaySessionId from negotiation. PositionTicks uses 10,000,000 ticks per second. Save audiobook resume position and restore it on explicit resume. [Emby playback check-ins](https://dev.emby.media/doc/restapi/Playback-Check-ins.html)
4. Persist the queue, current index, mode, resolved playlist ID, position and revision for process recreation and reconnect. Re-resolve media sources after reconnect. If the library changes between selection and streaming, handle playback denial or removal and avoid retrying that item in a loop.

### Optional map

`GET /Embify/v1/Map` returns the user's visible music count and currently indexed points. Example: `{"Total":2,"Points":[{"ItemId":"218","Name":"Northbound","Artist":"Aster","Album":"Night Lines","Genre":"Jazz","X":0.31,"Y":-0.12}]}`. Metadata fields can be absent. Coordinates are unitless and can move after library edits. The app can implement its entire playback flow using only the Next endpoint.

## Mobile implementation order

| Milestone | Deliverable and acceptance check |
| --- | --- |
| 1. Connection and library | Log in, browse Music and Audiobooks, display artwork and metadata. Switching accounts clears the old user's cached views. |
| 2. Phone playback | A Media3 player in a foreground MediaLibraryService owns playback, audio focus, notification controls and one MediaLibrarySession. Exercise direct play, transcoding, headphones disconnect, seek and resume. |
| 3. Continuation | Test a cold index, artist fallback, two albums with overlapping artists, a multipart next book in a playlist, direct-book playlist discovery, ambiguous membership, recent-play suppression and an exhausted library. Mock the documented reply while the plugin is unavailable. Race a delayed response against a queue edit and a repeated callback; assert a single append. |
| 4. Android Auto | Expose browsable roots for albums, tracks, playlists and audiobooks. Resolve MediaItem IDs and voice searches in the service. Steering-wheel next/previous, pause, seek and resume use the same media session as the phone. Declare the Android Auto media capability in the phone manifest and automotive_app_desc.xml. Test with the Desktop Head Unit while the phone UI is closed and across disconnect/reconnect. |
| 5. Integration | Run two users with disjoint library access. Confirm per-user results and history, a deleted seed, expired login, plugin unavailable, and network loss near the final track. Verify phone-to-car transfer continues the same queue and audiobook position. |

Android's MediaLibraryService guide covers the browse/session callbacks. The Android Auto media guide specifies the phone manifest declaration and resource. [MediaLibraryService](https://developer.android.com/media/media3/session/serve-content) · [Android Auto media declaration](https://developer.android.com/training/cars/media/auto) · [Desktop Head Unit](https://developer.android.com/training/cars/testing/dhu)
