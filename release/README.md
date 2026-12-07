# Install a release

Download a Linux x64 archive and SHA256SUMS from the repository's [GitHub Releases](https://github.com/JonnoFTW/Embify/releases). The standard archive uses CPU inference. The CUDA archive supports NVIDIA GPUs with CUDA 12 and cuDNN 9. Both include the .NET runtime, CLAP model and sqlite-vector extension. Emby Server and FFmpeg must already be installed.

Run these commands in the download directory, using the name of the archive you downloaded.

```sh
sha256sum --ignore-missing -c SHA256SUMS
tar -xzf embify-0.1.1-linux-x64.tar.gz
cd embify-0.1.1-linux-x64
sudo ./install.sh
```

The installer uses `/var/lib/emby` and service account `emby`. For another installation, run `sudo ./install.sh /path/to/emby-data service-account`. It stops an active `emby-server` systemd service while copying files and starts it afterward. Start Emby yourself if it runs through another service manager. For an Emby container, extract the archive and copy `plugins/Embify.dll` and `data/embify/` into the corresponding mounted program-data directories with the server stopped, then give the container's Emby account access.

The installer preserves your vector database and audiobook playlists. Open **Music atlas** in Emby to view indexing progress. Music embedding begins in the background. Vectors are stored in `data/embify/embify-v1.db`. Audiobook continuation follows the order of an Emby audio playlist. The companion Android app is developed separately.

## Build release archives

Use Python 3.11 or newer and the .NET 8 SDK on Linux. The script downloads pinned assets, verifies their hashes, builds from the current source and publishes a self-contained worker. The local post-build installation is disabled for this packaging build.

```sh
python3 release/build.py --version 0.1.1
python3 release/build.py --version 0.1.1 --cuda
```

Archives and SHA256SUMS are written to `dist/releases/`. The model and extension are cached in `dist/linux-x64/data/embify/`. Only source, documentation and packaging scripts belong in Git. Release archives are attached to GitHub Releases.

This first release targets Linux x64. Windows DirectML has been cross-built and needs runtime testing before a Windows release.
