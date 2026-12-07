# Embify

Embify continues an Emby queue with a track, an ordered album, or the next audiobook in an Emby playlist. Its Music atlas dashboard plots indexed music by acoustic similarity. The separate Android app owns playback, queue state and Android Auto integration.

- [Mobile integration guide and implementation plan](docs/mobile.md)
- [Machine-readable HTTP contract](docs/openapi.json)
- [Model selection, indexing design and release plan](docs/design.md)

## Install a release

Download an archive from [GitHub Releases](https://github.com/JonnoFTW/Embify/releases) and follow the [installation guide](release/README.md). Linux x64 archives include the worker, .NET runtime, CLAP model and sqlite-vector extension. The standard build uses CPU inference. A separate CUDA build supports NVIDIA GPUs with CUDA 12 and cuDNN 9.

The tracked [release folder](release/) contains the installer, packaging script and release notes. Generated archives are attached to GitHub Releases.

## Install from source

Use the .NET 8 SDK to build. The post-build target publishes a framework-dependent worker from the current source for the host platform. Install the .NET 8 runtime where the Emby service can find it. The plugin has been exercised on Emby Server 4.11.0.22 on Linux x64.

1. Stage the two runtime assets in `dist/linux-x64/data/embify/` for Linux x64, or `dist/<runtime-identifier>/data/embify/` for another platform. The release packaging script downloads these files when needed.
   - Save the pinned graph as `audio_model.onnx`. Its SHA-256 is `a1c2b43c44f71e0fa841a4b86700886c199bf87699ea45632c4d831bc6c88957`. [Download the model](https://huggingface.co/Xenova/clap-htsat-unfused/resolve/c28f2883575e590e04d3146ff0713c2448d691ba/onnx/audio_model.onnx)
   - Extract the sqlite-vector extension for the same platform as `vector.so`, `vector.dll` or `vector.dylib`. [sqlite-vector 1.2.0 binaries](https://github.com/sqliteai/sqlite-vector/releases/tag/1.2.0)
2. On Linux the build account needs write access to the Emby plugins directory and to `/var/lib/emby/data/embify`. The service account also needs write access to the latter for SQLite. For a first install using the standard Linux package, an administrator can provision the data directory with `sudo install -d -o "$(id -un)" -g emby -m 2770 /var/lib/emby/data/embify` from the build user's shell.
3. Build the plugin project or build the solution in Rider. When the configured plugins directory exists, the build installs the worker, model and sqlite-vector in the data directory and copies `Embify.dll` into the plugins directory. Existing SQLite data is preserved.

```sh
dotnet build Embify/Embify.csproj -c Release
```

The default plugins directory is `/var/lib/emby/plugins` on Linux and `C:\Destination` on Windows. For a custom installation, pass `-p:EmbyPluginsDir="/path/to/plugins"`. The runtime destination defaults to the sibling `data/embify` directory. Override it with `-p:EmbyDataDir="/path/to/data/embify"`. The build also accepts `EmbyAssetsDir` for an existing asset cache and `EmbyRuntimeIdentifier` for a different target platform.

The default worker uses CPU inference. To install a Linux NVIDIA worker, add `-p:OrtPackage=Microsoft.ML.OnnxRuntime.Gpu.Linux` to the build and make CUDA 12 and cuDNN 9 visible to the Emby service. For Windows x64 DirectML, use `-p:EmbyRuntimeIdentifier=win-x64 -p:OrtPackage=Microsoft.ML.OnnxRuntime.DirectML`. [CUDA requirements](https://onnxruntime.ai/docs/execution-providers/CUDA-ExecutionProvider.html) · [DirectML provider](https://onnxruntime.ai/docs/execution-providers/DirectML-ExecutionProvider.html)

Make FFmpeg available to the Emby service. Embify detects the Linux package's `/opt/emby-server/bin/emby-ffmpeg` wrapper. For a custom installation set `EMBIFY_FFMPEG` to the absolute executable path in the service environment. Restart Emby to load a new plugin assembly. The worker creates `data/embify/embify-v1.db` when it first runs. Use **Music atlas → Refresh map** to see indexing coverage.

For a manual worker check, build `Worker/Embify.Worker.csproj`. The build copies staged runtime assets into its output directory. Run from that directory and supply an operation and a JSON array on standard input; for example, on Linux:

```sh
cd Worker/bin/Debug/net8.0
printf '[]' | ./Embify.Worker map
```

This creates a local `embify-v1.db` and returns `[]` for an empty database. In Rider, set the worker's working directory to its build output and supply an operation plus redirected JSON input. To use Embify with your library, build/install the plugin and restart Emby, which launches the worker with the installed data directory as its working directory.

### Audiobook playlists

Create an Emby audio playlist containing the books in the desired reading order. Adding a multipart book expands it to its playable files. Use an **Audiobooks** library and set disc and track numbers on multipart books. Embify groups those files by album ID and returns the next book's complete file sequence in disc/track order. Playlist entries from other library types are ignored.

When playback starts in a playlist, the app sends its `PlaylistId` with the continuation request. For a book selected directly from the library, the app omits that field and Embify finds an accessible playlist containing the book. The response includes the resolved playlist ID for later requests. If several playlists contain the book, the response has reason `ambiguousPlaylist` and the app can let the user choose one. If a book repeats in a playlist, its first occurrence determines continuation. [Mobile contract](docs/mobile.md) · [Emby audiobook naming](https://emby.media/support/articles/Audio-Book-Naming.html)

Build without installing locally by passing `-p:InstallEmbyOnBuild=false`.
