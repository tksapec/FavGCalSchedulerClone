# Third-party license text sources

The `MIT.txt` and `Apache-2.0.txt` files are unmodified texts from the SPDX License List repository (`https://github.com/spdx/license-list-data`), branch commit `cc4fe1ac462bd3ad3c81a07234baf7d9541ee871`, under `text/`. SHA-256:

- `MIT.txt`: `b05785f9f18e6716bab63424b11454513b9943a222595b70411009202fc592b5`
- `Apache-2.0.txt`: `074e6e32c86a4c0ef8b3ed25b721ca23aca83df277cd88106ef7177c354615ff`

The release script includes a NuGet package's own top-level license and third-party notice files when present. If a package declares an SPDX expression but contains no license text, it includes the corresponding SPDX text under that package's ID and version. Self-contained Windows x64 output also includes the exact license/notice documents from the restored .NET runtime, Windows Desktop runtime, and apphost NuGet packs; framework-dependent output records the external .NET runtime requirements and does not copy those runtime-pack files.

The repository does not declare an application `LICENSE` file. The release manifest records that fact and the script warns that the rights holder must confirm application distribution terms. This inventory does not make a legal compliance determination.
