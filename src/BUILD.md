# Build Porta on Windows

Use Windows x64 and the .NET 10 SDK. Run these commands in the `src` directory of the checkout. Keep the root LICENSE file in place. It is embedded in the executable with ThirdPartyNotices.txt.

```powershell
dotnet restore .\Porta.csproj --locked-mode
dotnet publish .\Porta.csproj -c Release -r win-x64 --self-contained true --no-restore -o .\publish
```

The unsigned output is `publish\Porta.exe`. The app embeds the Windows desktop runtime, translations and dependency notices.

## Integration tests

Use a Windows desktop session and Python 3.12. Keep the test environment and results outside the source tree.

```powershell
py -3.12 -m venv ..\.venv
..\.venv\Scripts\python.exe -m pip install asyncssh==2.25.0
dotnet build .\tests\Check.csproj -c Release
..\.venv\Scripts\python.exe .\tests\loopback.py .\tests\bin\Release\net10.0-windows\win-x64\Check.exe ..\test-results
```

The harness starts an ephemeral SFTP server on the loopback interface. It creates its own test password, host key and app settings. Each run leaves an isolated fixture directory and rendered screenshots under `test-results`. Allow about 400 MB of free disk space per run.

The checks exercise all nine languages, host key rejection, login, password storage, Unicode paths, duplicate names, cancellation, folder navigation, uploads and Windows Shell virtual-file downloads. They compare the SHA-256 digests of transferred files. The UI tests render offscreen and invoke drop handlers programmatically.

## Translation files

The app embeds the JSON dictionaries under `Locales`. Keep keys and numbered placeholders consistent with `en.json`. Add new choices and Windows display-language mappings in `Locale.cs`. The language selector preserves the active session and saved preferences.

## Notices

The application code uses the [MIT license](../LICENSE). Review [third-party notices](ThirdPartyNotices.txt) when changing dependencies.
