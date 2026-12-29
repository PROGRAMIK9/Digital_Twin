# HoloLens 2 setup

Unity 2022.3.62f3, MRTK 2.8.3, Unity OpenXR 1.14.3 and Microsoft Mixed Reality OpenXR Plugin 1.11.2.

The Microsoft plugin is in `Packages/MixedReality`. It came from Microsoft's Mixed Reality package feed, and its SHA-1 matches the one published there (`fc4cfd98b4564cbf3236d647f38b02374e5d004e`). Unity also installs AR Foundation, which the plugin needs, so the first import requires an internet connection.

**Do not update Unity or the Unity OpenXR package for this project.** Microsoft lists 2022.3.62f1 and OpenXR 1.14.3 as the last versions with HoloLens 2 support ([source](https://learn.microsoft.com/en-us/windows/mixed-reality/develop/unity/choosing-unity-version)). This project uses the later 2022.3.62f3. Its release notes do not mention removing HoloLens support, and [another project](https://github.com/youngbin0212/UVR_kyb_object_tracker) builds for HoloLens 2 with it, but that is not an official guarantee. If a build fails inside Unity for no clear reason, try 2022.3.62f1 on a copy of the project.

## 1. Install the tools

This command lists the first thing that is still missing. It starts nothing and changes nothing. Run it from the folder that contains `Digital_Twin`:

```powershell
powershell -ExecutionPolicy Bypass -File tools\build-hololens.ps1 -CheckOnly
```

1. **Unity Hub > Installs > 2022.3.62f3 > gear > Add modules**: select **Universal Windows Platform Build Support**.
2. **Visual Studio Installer > Visual Studio 2022 > Modify**. Select these workloads:
   - .NET desktop development
   - Desktop development with C++
   - Universal Windows Platform development (called WinUI application development in some versions)
   - Game development with Unity
3. Under **Individual components**, also select:
   - Windows 11 SDK 10.0.22621.0. The newer 10.0.26100 lacks the WindowsMobile extension that Unity's project refers to; the build script picks a suitable SDK
   - USB Device Connectivity
   - C++ Universal Windows Platform tools (v143)
   - MSVC v143 C++ ARM64/ARM64EC build tools
4. Restart Unity.

## 2. Configure the project

In Unity, run **PipeLab > HoloLens > 2. Configure Project**. It is safe to run again. It:

- enables OpenXR, hand tracking, and the hand, eye gaze and motion controller profiles
- sets single pass instanced rendering and 16-bit depth submission
- enables the InternetClient, InternetClientServer, PrivateNetworkClientServer, SpatialPerception and GazeInput capabilities
- selects IL2CPP, ARM64, Direct3D 11 and the Low quality level for UWP
- gives the scene a copy of MRTK's HoloLens 2 profile without the diagnostics overlay, and a transparent black camera background
- turns off app remoting, and Play mode remoting when no headset address is set
- allows plain HTTP in development builds only

**1. Validate Setup** reports problems without changing project settings.

The project already had the Microphone and WebCam capabilities. The setup leaves them on; remove them in Player Settings if you do not use voice commands or the camera.

ARM64 is a per-user editor setting, so run Configure once on every PC that builds the app.

From PowerShell, with the project closed in Unity:

```powershell
$unity = "C:\Program Files\Unity\Hub\Editor\2022.3.62f3\Editor\Unity.exe"
$args = '-batchmode', '-projectPath', "`"$PWD`"", '-logFile', 'Logs\hololens-setup.log',
        '-executeMethod', 'PipeLab.Integration.EditorTools.PipeLabHoloLensSetup.ConfigureBatch'
(Start-Process $unity $args -Wait -PassThru).ExitCode   # 0 means success
```

Use `ValidateBatch` to check only.

## 3. Try it without a headset

Press Play. MRTK simulates hands: hold **Space** for the right hand or **Left Shift** for the left, move the mouse, and left-click to pinch.

To stream Play mode to a real headset, install **Holographic Remoting Player** on it. Then use **PipeLab > HoloLens > Editor Remoting to Headset > Enable**, and enter the address the player shows under **Mixed Reality > Remoting > Holographic Remoting for Play Mode**.

## 4. Build

Close the project in Unity, then run this from the folder that contains `Digital_Twin`:

```powershell
powershell -ExecutionPolicy Bypass -File tools\build-hololens.ps1 -Server http://192.168.1.20:8000
```

It checks this PC, applies the settings from step 2, exports from Unity, compiles for ARM64 and writes a signed app package. `-Server` is optional: it is the address the app tries until someone saves another one on the headset (see step 6). Logs are in `Digital_Twin\Logs`: `hololens-export.log` and `hololens-msbuild.log`.

- The first run takes much longer, because Unity imports the whole project for UWP.
- The project stays on the UWP platform afterwards. For PC work, switch back in **File > Build Settings**, or start Unity with `-buildTarget Win64`.
- Unity keeps the existing app project, including its manifest, when it builds into the same folder again. After changing the package name, capabilities or certificate, build into an empty folder with `-OutDir`.
- `-SkipExport` compiles the last export again.

You can also build by hand: **PipeLab > HoloLens > 3. Build Visual Studio Solution**, then open the solution in `Builds/HoloLens`.

If the build reports paths that are too long, use a short folder such as `-OutDir C:\hl`.

## 5. Deploy

Prepare the headset once: open **Settings > Update > For developers**, then turn on **Use developer features**, **Device discovery** and **Device Portal**.

### With Visual Studio, over USB or Wi-Fi

1. Turn on **Developer Mode** in Windows Settings if Visual Studio asks for it.
2. Open the `.sln` from `Builds/HoloLens` in Visual Studio 2022.
3. Select **Release** and **ARM64**. Do not use Master: the app needs a development build for plain HTTP.
4. If **Device** is not offered as a target, right-click the UWP project and choose **Set as Startup Project**.
5. Choose the connection:
   - **USB:** connect the cable and select **Device**.
   - **Wi-Fi:** select **Remote Machine**. In **Project > Properties > Debugging**, enter the headset's IP address and set authentication to **Universal (Unencrypted protocol)**.
6. Choose **Debug > Start Without Debugging**.
7. The first time, Visual Studio asks for a PIN. On the headset, select **Pair** under **For developers** to show it.

### With the app package, in a browser

This needs no Visual Studio on the PC that installs the app.

1. Find the headset's address:
   - **Wi-Fi:** **Settings > Network & Internet > Wi-Fi > Advanced options**.
   - **USB:** the **Ethernet** address at the bottom of **For developers** (it starts with 169.254).
2. Open `https://<that address>` on the PC. The browser warns about the certificate, which is expected for Device Portal. The first time, select **Request pin** and choose a user name and password.
3. Under **Apps > Deploy apps**, select **Install Certificate** and choose the `.cer` file beside the app package. Do this once per certificate. The current one is valid until June 2027.
4. Select **Local Storage**, choose the `.msix` or `.appx` package, tick the framework packages option, and add the files from `Dependencies\ARM64`.
5. Select **Install**, then start the app from **All apps** on the headset.

### From PowerShell, over USB

This is how the app was first installed, on 29 December 2026. Find the headset's address with `Resolve-DnsName <headset name>.local`. The first time, add `-pin` with the PIN from **For developers > Pair**. Use the **x64** tool; the x86 one fails with 0x8007000B.

```powershell
$app = "Digital_Twin\Builds\HoloLens\AppPackages\PipeLab\PipeLab_1.0.0.0_ARM64_Test"
& "C:\Program Files (x86)\Windows Kits\10\bin\10.0.26100.0\x64\WinAppDeployCmd.exe" install -file "$app\PipeLab_1.0.0.0_ARM64.appx" -dependency (Get-ChildItem "$app\Dependencies\ARM64\*.appx").FullName -ip 169.254.140.223
```

### Without a headset: HoloLens 2 Emulator

This PC meets the listed requirements (Windows 11 Pro, 4 cores, 16 GB memory, virtualisation on), but Hyper-V is off and the emulator is not installed.

1. As administrator, run `Enable-WindowsOptionalFeature -Online -FeatureName Microsoft-Hyper-V -All`, then restart.
2. Install the latest build from the [emulator archive](https://learn.microsoft.com/en-us/windows/mixed-reality/develop/advanced-concepts/hololens-emulator-archive).
3. Build with `-Platform x64`. The emulator does not run ARM64 apps.
4. In Visual Studio, select **Release**, **x64** and the HoloLens 2 Emulator, then **Debug > Start Without Debugging**.

The emulator does not show real headset performance.

## 6. Connect to the backend

On the headset, `127.0.0.1` means the headset itself, so use the PC's address.

1. Connect the PC and the headset to the same private network. Guest and campus Wi-Fi often block devices from reaching each other.
2. Start the backend so other devices can reach it:

   ```powershell
   uvicorn backend.app.main:app --host 0.0.0.0 --port 8000
   ```

3. Find the PC's address with `ipconfig` (IPv4 Address, for example `192.168.1.20`).
4. Windows must treat the network as private, or the rule below has no effect. When checked on 29 December 2026, this PC's Wi-Fi was set to **Public**. Change it only for a network you trust: **Settings > Network & internet > Wi-Fi > (network) properties > Private network**. If Windows asks, allow Python on **private** networks only. To add the rule yourself, run this as administrator:

   ```powershell
   New-NetFirewallRule -DisplayName "PipeLab API" -Direction Inbound -Protocol TCP -LocalPort 8000 -Action Allow -Profile Private -RemoteAddress LocalSubnet
   ```

5. In the headset's Edge browser, open `http://192.168.1.20:8000/health`. It should show `"status":"ok"`.
6. Unless the app was built with this address, enter `http://192.168.1.20:8000` as the server address in the app settings. The headset remembers it. Environment variables set on the PC do not reach the headset.

The API has no login, and anyone who can reach it can change the project. Use it only on a network you trust. For anything else, put it behind HTTPS and authentication, then set **Allow downloads over HTTP** to **Not allowed**.

## Troubleshooting

| Problem | Check |
|---|---|
| The app opens as a flat window | Run Validate Setup; OpenXR must be enabled on the UWP tab |
| Hands do not respond | Hand Tracking and the Microsoft Hand Interaction Profile must be on for UWP |
| "Insecure connection not allowed" | The build is not a development build, or the server address should be HTTPS |
| The server cannot be reached | Test `/health` in the headset's browser, then check the firewall and that uvicorn uses `0.0.0.0` |
| No UWP option in Unity | The UWP module is missing, or Unity was not restarted after installing it |
