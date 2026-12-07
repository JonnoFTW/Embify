Embify v0.1.1 prerelease for Emby Server, tested on 4.11.0.22 on Linux x64.

- Similar track and complete album continuation with recent-play and queue exclusions.
- Audiobook continuation through Emby audio playlists, including automatic playlist lookup.
- Automatic CLAP audio embeddings stored in SQLite with sqlite-vector.
- Interactive Music atlas with search, pan, zoom and a PCA projection.
- Versioned HTTP API, OpenAPI specification and companion Android/Android Auto implementation guide.
- SQLitePCLRaw 3.0.5 with native SQLite 3.53.4.

Download the standard Linux x64 archive for CPU inference or the CUDA archive for NVIDIA acceleration. The archives include the model, native extensions and .NET runtime. The CUDA build requires CUDA 12 and cuDNN 9.

Verify the archive using SHA256SUMS, extract it, and run `sudo ./install.sh`. The installer restarts an active emby-server service. See release/README.md in the repository for custom directories and container installation.

The companion Android application is separate. Recommendation relevance on large real-world libraries and Windows GPU execution still need broader testing.
