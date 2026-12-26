# 7-Zip (7za.exe)

This folder holds the **unmodified** `7za.exe` console binary used by
`GreedyBackup.Core.Archivers.SevenZipArchiver`. It is invoked as a separate
external process — it is **not** linked into or embedded in the GreedyBackup
executable.

## License

7-Zip is distributed under the **GNU LGPL 2.1+** (with a few components under
the BSD 3-clause license and the unRAR restriction, which does not apply to the
standalone `7za.exe` console build).

Because GreedyBackup only *executes* the unmodified `7za.exe` as a separate
program, this is permitted by the LGPL without requiring GreedyBackup to be
open-sourced or relinked.

Before distributing GreedyBackup, the official `License.txt` from the 7-Zip
package (https://www.7-zip.org) **must** be placed next to `7za.exe` in the
installed application folder, and the use of 7-Zip must be mentioned in the
application's About dialog and README (see `docs/THIRD_PARTY_LICENSES.md`).

## Obtaining the binary

Download the "7-Zip Extra" or standard 7-Zip package for Windows x64 and copy
`7za.exe` (and `License.txt`) into this folder. The binary is intentionally not
committed to source control.

Set the environment variable `GREEDYBACKUP_7ZA` to override the binary location
for tests, or place `7za.exe` here.
