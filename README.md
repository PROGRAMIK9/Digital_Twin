# Mixed Reality-Integrated IoT System for Real-Time Environmental and Fluid Management: A Digital Twin Architecture

An interactive Mixed Reality (MR) spatial application built for and natively deployed to the Microsoft HoloLens 2. The application visualizes real-time Internet of Things (IoT) telemetry by establishing a low-latency connection with an ESP32 microcontroller network processing physical sensor arrays (soil moisture and fluid flow rates). This architecture overlays real-time diagnostics and predictive mechanical degradation models directly onto real-world infrastructure in a standalone, untethered spatial computing environment.

---

## 🚀 Key Features

* **Native HoloLens Deployment:** Built, compiled, and deployed directly as a standalone UWP ARM64 application running natively on Microsoft HoloLens 2 hardware.
* **1:1 Spatial Telemetry Overlays:** Implements HoloLens spatial tracking to anchor live telemetry panels directly over physical plumbing hardware.
* **"True Twin" Physics Engine:** Runs a state-driven 1Hz calculation loop natively on the headset that evaluates fluid dynamics (Bernoulli’s approximation) and pipe hoop stress to simulate degradation and failure states.
* **Dual Mode Operations:** Includes an interactive runtime simulation mode (using an MRTK `PinchSlider` dashboard) and a live hardware broadcast stream mode via direct WebSocket communication.
* **Catastrophic State Management:** Features a strict State Machine that handles material corrosion, real-time cone leak sprays, and structural breakage with custom dynamic particle animations.
* **Asynchronous Reconnect Pacemaker:** A robust background coroutine that prevents data dropouts by silently auto-reconnecting to the ESP32 WebSocket endpoint if the Wi-Fi signal drops.

---

## 🛠️ Tech Stack & SDKs

### Spatial & Graphics Pipelines

* **Unity Engine 6 (6000.0.x):** Core environment engine running the Universal Render Pipeline (URP).
* **Mixed Reality Toolkit (MRTK v2.8):** Foundation for spatial hand configurations, near-interaction boundaries, and holographic UI mechanics.
* **OpenXR Plugin:** Configured with Microsoft Hand and Eye Gaze Interaction Profiles for native inputs.

### Embedded Firmware & Networking

* **C++ (Arduino IDE):** Event-driven interrupt calculations executing on an ESP32 microcontroller board.
* **NativeWebSocket:** Embedded Unity network wrapper managing direct, low-latency client-to-device socket communication between the HoloLens and the ESP32.

---

## 📂 Repository Structure

```text
├── Asset_Sources/            # Optimized 3D model resources (.fbx, .obj)
├── Unity_MR_Project/         # Core Unity URP source project directory
│   └── Scripts/
│       ├── IotConnection1.cs        # Main WebSocket broker, Reconnect Coroutine, and State Machine
│       ├── WaterStreamController.cs # Dynamic texture scrolling shader and alpha color-blending
│       └── SimulationDashboard.cs   # Translates MRTK slider events to simulation space variables
└── ESP32_Firmware/
    └── src.ino               # Embedded C++ script for sensor polling, interrupts, and WS broadcasting

```

---

## ⚙️ Engineering Parameters & Physics Logic

The system is calibrated strictly to match standard **1-inch Nominal Schedule 40 PVC Pipe** specifications:

* **Outside Diameter (OD):** 1.315 Inches
* **Minimum Wall Thickness:** 0.133 Inches
* **Flow Equation:** `FlowRate = sqrt(PSI) * 4.5` (Approximated from Bernoulli's Principle).
* **Material Fatigue Thresholds:**
* *0 - 70 PSI (Safe Zone):* 0% degradation.
* *71 - 100 PSI (High Stress):* Deducts 1.5% structural pipe health per tick.
* *101 - 120+ PSI (Critical Overpressure):* Deducts 6% structural health per tick.
* *0% Health:* Triggers immediate physical mesh separation and active system failure waterfall rendering.



---

## 🛠️ Quick Start & Installation

### 1. Hardware Firmware Setup

1. Open `ESP32_Firmware/src.ino` inside the Arduino IDE.
2. Update your target network connection configurations:
```cpp
const char* ssid = "YOUR_HOST_HOTSPOT_SSID";
const char* password = "YOUR_PASSWORD";

```


3. Attach your physical sensors to the microchip: **Pin 34** for Analog Soil Moisture and **Pin 27** for the Digital Flow Meter interrupt loop.
4. Compile and flash the payload to your ESP32 board. Note the assigned local IP address of the ESP32 from the serial monitor.

### 2. Unity Configuration

1. Open the project inside **Unity Engine 6** using the **Universal Render Pipeline**.
2. Locate the object holding `IotConnection1.cs` in the scene hierarchy and ensure the WebSocket IP string field matches your ESP32's local IP address (`ws://<esp32-ip>:81`).

### 3. Native UWP Compilation & Deployment

1. Go to `File -> Build Settings` and switch the platform to **Universal Windows Platform**.
2. Configure settings for HoloLens 2 deployment:
* **Target Device:** HoloLens
* **Architecture:** ARM64
* **Build Type:** D3D Project


3. Click **Build**, create a build folder, and open the generated `.sln` solution file in **Visual Studio**.
4. Set the build configuration to **Release**, architecture to **ARM64**, and target to **Device** (if plugged via USB) or **Remote Machine** (via Wi-Fi deployment using your HoloLens IP).
5. Run `Build -> Deploy Solution` to install the standalone application natively onto the headset.

---

## 🤝 Contributors

* **M Aaryamann Prabhu** (USN: 1RV25MC052)
* Department of Master of Computer Applications, **RV College of Engineering®**, Bengaluru.
* Project Guided by: **Dr. Andhe Dharani** (Professor, Dept. of MCA, RVCE).

---

## 📝 License

This project is prepared strictly as an evaluation requirement for the course **Extended Reality (MCA225C3)** Experiential Learning curriculum framework. All code blocks remain free to reference under open-source software methodologies.
