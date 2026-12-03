# Third-party license text sources

The `MIT.txt` and `Apache-2.0.txt` files are unmodified texts from the SPDX License List repository (`https://github.com/spdx/license-list-data`), branch commit `cc4fe1ac462bd3ad3c81a07234baf7d9541ee871`, under `text/`. SHA-256:

- `MIT.txt`: `b05785f9f18e6716bab63424b11454513b9943a222595b70411009202fc592b5`
- `Apache-2.0.txt`: `074e6e32c86a4c0ef8b3ed25b721ca23aca83df277cd88106ef7177c354615ff`

The release script includes a NuGet package's own top-level license and third-party notice files when present. If a package declares an SPDX expression but contains no license text, it includes the corresponding SPDX text under that package's ID and version. It also carries the exact `.nuspec` for those fallback packages so the package-published copyright field (or its absence) is inspectable. NodaTime 3.2.2's exact upstream license and notice are included because its official nupkg has no license file, notice, or nuspec copyright field. Both FDD and SCD include the exact apphost-pack license/notice because both contain a win-x64 apphost executable. FDD records external .NET/Windows Desktop framework requirements but does not include their runtime-pack files; SCD includes the framework runtime-pack documents corresponding to the bundled runtime.

The repository does not declare an application `LICENSE` file. The release manifest records that fact and the script warns that the rights holder must confirm application distribution terms. This inventory does not make a legal compliance determination.
# Verified package copyright and upstream notice evidence

The base MIT/Apache-2.0 files above are the unmodified SPDX License List texts. SPDX MIT contains the standard `<year> <copyright holders>` template; it does not identify a particular package copyright holder. For the 11 packages whose package root did not contain a full license text, the release script now includes the original, identity-matched `.nuspec` alongside the SPDX license text. The release manifest also exposes each package's exact nuspec `copyright` value as `copyright`, or `null` with `copyrightSource: not-declared-in-package-nuspec` when the package makes no such declaration.

Each package below was downloaded from the official NuGet flat-container URL shown by its ID/version. The downloaded bytes' Base64 SHA-512 matched that package's NuGet `.nupkg.sha512` value in the restored cache. This binds the inspected nuspec metadata to the exact package version; it does not make an undeclared copyright assertion.

| Package/version | NuGet `.nupkg` Base64 SHA-512 | Exact nuspec copyright |
| --- | --- | --- |
| Ical.Net 5.2.3 | `hUkk3xYsSYABDBSJReTMgJdHTXm5oDx86ELOJUFpIIfc1lt8XwYQqrZuwTJ+BU0HPhpvhnUr8ANDfBT6KCdI7Q==` | `Copyright 2007-2026 ical-org` |
| Microsoft.Data.Sqlite 10.0.8 | `zWXakTgWGE20nfXARnxvwmo5ypWOsAfZdQL5jkeyZuobUEye4ZWSsaBLvKnHxf7pKuNVX1LqqSlrrVNXhMQGZA==` | `© Microsoft Corporation. All rights reserved.` |
| Microsoft.Data.Sqlite.Core 10.0.8 | `3gV3P+2kxD/pAkd9Nc07SKYzuBNMCrkQxQMFvgG96vFWOHN0H8j+ZfYPhFGpxIEkx2XZTpqecgP8XEpLWHg9Cw==` | `© Microsoft Corporation. All rights reserved.` |
| Microsoft.Extensions.DependencyInjection 10.0.0 | `jKVOffyzW7yqmikvAQf69oCKjPlMiHmnqv4xroQRdNKQCYlUIc4rvJv6/YbQyqvUArvrzITxlhd0dA3MFVIpuw==` | `© Microsoft Corporation. All rights reserved.` |
| Microsoft.Extensions.DependencyInjection.Abstractions 10.0.0 | `R1JUmDhx81zXARj7/3QwSexiO9lNE2PBPXyK47sblSGIOl4Jd60iLY8wtmJ/NzhpXtPBiSOTMn2KFYuf7QaRIw==` | `© Microsoft Corporation. All rights reserved.` |
| NodaTime 3.2.2 | `hEWuDyT8VW5qaFTURZD/QxtAex3bZibkXM308qtEmkdyIFq3+P6PYK7cUCbUQqsrahKBl+6tKpgIiA+Lw+sp2w==` | Not declared in the package nuspec. The exact repository commit embedded in that nuspec is `e56daa2599a4d1917065c015bda923e7a352a236`; its original `LICENSE.txt` and `NOTICE.txt` are included. The NOTICE attributes derived Joda Time portions to Joda.org and Stephen Colebourne. No separate NodaTime copyright-holder statement was found, so none is inferred from the package author. |
| SQLitePCLRaw.bundle_e_sqlite3 3.0.5 | `EvmAAUwl8MPiDHszFBiTP8hMdjW2VZfOqwnCDqAMBVBDyGa++GFOprw416SE2P8znUOHu+dgvIkvTicCzSOrLw==` | `Copyright 2014-2026 SourceGear, LLC` |
| SQLitePCLRaw.config.e_sqlite3 3.0.5 | `CiXpXuMj3f64/JINJlUbSv7YVKPZ3agzw1BzMasgQ+DJ8W1iwhAFYDc6/CDlTT9p9Cq91tpude99zA6oYbWvEg==` | `Copyright 2014-2026 SourceGear, LLC` |
| SQLitePCLRaw.core 3.0.5 | `JCCdZVJ+D4K7ThUbYQGV05y0cyiRzh8OK6CWU3HaOB8eY2zZJWrn3Ft2xgTjbTO3ymOv3gnmqKQKmy/LXwGqAw==` | `Copyright 2014-2025 SourceGear, LLC` |
| SQLitePCLRaw.provider.e_sqlite3 3.0.5 | `cW7pWhJGlc5bLiyDRQnmaZFYW1rRhDtMxtE1/geN/i0uhnoug5eN7wm4aRgzNwgDJR95JTflkgNFUFSsJPgsyQ==` | `Copyright 2014-2025 SourceGear, LLC` |
| System.Security.Cryptography.ProtectedData 10.0.0 | `teHxNzoQmQKZz4y0rF/bdfZbHe7JuLujMDJ0Ec+mhdy9/55AbOnGXqOaQ8nlJVVdSeMw8xOL3LDzAce1qFBeBw==` | `© Microsoft Corporation. All rights reserved.` |

The exact NodaTime source files were fetched from `https://raw.githubusercontent.com/nodatime/nodatime/e56daa2599a4d1917065c015bda923e7a352a236/LICENSE.txt` and `.../NOTICE.txt`. SHA-256: LICENSE `cfc7749b96f63bd31c3c42b5c471bf756814053e847c10f3eb003417bc523d30`; NOTICE `b20873f8469e39d5d09bfbafa9ceb101d555cf8de61f8c2a31394161d3b4c6dd`. The files in `upstream/` are byte-for-byte copies. The NuGet package `.nuspec` for NodaTime declares author/repository but no copyright field; the absence is kept explicit in the manifest and is not filled by inference.

These checks establish the contents and provenance of the inspected dependency documents only. They are not a legal review or a guarantee of all redistribution obligations. The application itself still has no declared LICENSE; its terms remain for the rights holder to decide.
