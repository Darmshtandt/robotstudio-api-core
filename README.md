# RobotStudio API Core

An experimental local HTTP bridge for ABB RobotStudio. It provides station status, a list of graphical objects, and creation of an empty test station. It does not control RAPID, motors, or robot motion. This independent project is not affiliated with or endorsed by ABB.

## Requirements and status

- Windows, RobotStudio 2026.1 or later and a compatible RobotStudio SDK; .NET 10 SDK to build. ABB documents a RobotStudio Premium license requirement for add-ins referencing `ABB.Robotics.RobotStudio.dll`; check the applicable ABB license terms for your installation.
- Tested on one RobotStudio 2026.3 installation: installing an `.rspak` through RobotStudio, loading its DLL, creating an empty station, listing an empty station and a station containing an empty part, and selected HTTP rejection responses. Other installations, versions, real controllers and concurrent use have not been comprehensively tested.
- This is an early foundation, not a general-purpose robot control API. `GET /api/status` does not report RAPID execution, motor, controller mode or coordinator state.

ABB RobotStudio and its SDK are separate proprietary products. Their DLLs are referenced from the local installation and are not distributed by this repository. Consult ABB's [SDK documentation](https://developercenter.robotstudio.com/api/robotstudio/) and its license terms.

## Build and offline tests

From the repository root, in PowerShell:

```powershell
dotnet build .\src\RobotStudioApiCore.csproj
dotnet run --project .\tests\RobotStudioApiCore.Tests.csproj
```

The default RobotStudio binary directory is `C:\Program Files (x86)\ABB\RobotStudio 2026\Bin`. For another installation, pass `-p:RobotStudioBin="C:\path\to\RobotStudio\Bin"` to `dotnet build`. The offline tests cover request policy only; they do not exercise RobotStudio or HTTP.

## Loading the add-in

`src/RobotStudioApiCore.rsaddin.template` is a development manifest. Copy it to an appropriate RobotStudio add-in location with a `.rsaddin` extension, replace its placeholder path with the build output directory, and follow ABB's [add-in instructions](https://developercenter.robotstudio.com/api/robotstudio/articles/How-To/Add-Ins/Running-an-Add-In.html). An experimental `.rspak` was installed and loaded on one RobotStudio 2026.3 installation; installation on another system remains unverified. If another copy of this add-in is already registered, RobotStudio may report duplicate application identifiers; inspect the installed versions and loaded assembly path before testing. Do not replace a DLL loaded by a running RobotStudio process. Preserve the current station, unsaved work, controller state and simulation results before restarting.

To build an experimental `.rspak` locally, run `.\scripts\package.ps1` in PowerShell with .NET 10 on `PATH`. Use `-RobotStudioBin 'C:\path\to\RobotStudio\Bin'` for a non-default installation. The script creates an archive in `dist` and refuses to overwrite an existing archive; it does not install the package. Follow ABB's [package installation instructions](https://developercenter.robotstudio.com/api/robotstudio/articles/How-To/Add-Ins/Installing-an-Add-In.html) in a suitable test environment.

For this developer's existing test installation, the experimental `scripts/development.ps1` builds and deploys a separate autoloading development add-in, and disables autoload in the original `RobotStudioApiCore-Test-0.1.0` package. This local helper requires that exact pre-existing package and refuses to operate while RobotStudio is running; close it safely after protecting projects, controller state and simulation results. `-Launch` attempts to start RobotStudio and verify the loaded assembly path; startup and automatic verification are not yet reliable. It does not test `.rspak` installation and is not a general installer.

## API and security

When loaded, the bridge listens on `http://127.0.0.1:8766/`. It creates a fresh token in `%LOCALAPPDATA%\RobotStudioApiCore\token.txt` at startup. Supply the token in the `X-RobotStudio-Token` request header. Requests with an `Origin` header or a Host other than `127.0.0.1:8766` are rejected. Do not expose the listener to a network, publish the token, or print it in logs. Other local processes able to read the token file can access the API; this is not a security boundary against them.

For example, after loading the add-in, obtain status without displaying the token:

```powershell
$token = (Get-Content "$env:LOCALAPPDATA\RobotStudioApiCore\token.txt" -Raw).Trim()
Invoke-RestMethod 'http://127.0.0.1:8766/api/status' -Headers @{ 'X-RobotStudio-Token' = $token }
```

- `GET /api/status`: active station name and file path, dirty flag, simulation state, loaded assembly path and UTC timestamp. Station fields may be null.
- `GET /api/objects`: graphical objects in the active station, including global translations in metres and Euler ZYX angles in radians. An object origin is not necessarily its TCP or geometric centre.
- `POST /api/station/create-test`: creates and saves a new empty station under `%LOCALAPPDATA%\RobotStudioApiCore\TestStations`. It requires no open projects and a simulator state of `Init`, `Ready` or `Stopped`. It does not copy a station or create a controller or motion. A timeout or error can occur after partial execution; inspect the actual state and files before retrying.

Do not close an active station, stop a simulation or run robot motion merely to test this API. Use a separately agreed test scenario and preserve unsaved data and transient objects.

## Contributing

Please open an issue to discuss substantive changes before submitting a pull request. Run the offline tests before submitting. A full add-in build requires a compatible local ABB installation; the CI workflow only runs offline request-policy tests and does not validate the add-in or RobotStudio integration.

## License

The code in this repository is available under the [MIT License](LICENSE). ABB software, SDK and trademarks remain subject to ABB's terms.
