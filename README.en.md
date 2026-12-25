<p align="center"><img src="docs/logo.png" width="96" alt="DriveUP"></p>

<h1 align="center">DriveUP</h1>

<p align="center">Drivers, tuning, sensors and a stress test for Windows 10 and 11</p>

<p align="center">
<a href="https://github.com/DenHaIz/DriveUP-exe/releases/latest/download/DriveUP.exe"><b>Download</b></a>
&nbsp;·&nbsp; <a href="https://github.com/DenHaIz/DriveUP-exe/releases/latest">Release and SHA-256</a>
&nbsp;·&nbsp; <a href="README.md">Русский</a>
</p>

---

## Drivers

- Searches Windows Update, the Microsoft catalog and the NVIDIA, AMD, Intel, Lenovo, ASUS, HP and Dell sites. Radeon drivers are downloaded from the AMD site by hand.
- Installs from a folder, `.inf`, `.zip` and `.cab`.
- Backup, restore and removal of old versions from the driver store.
- Missing Visual C++, .NET and DirectX.

![Drivers](docs/en/updates.png)

## Tuning

- Games, Work and Quiet profiles; every setting can be switched on or off separately.
- Power plan, EPP, boost and core parking, services, tasks, startup, ads, built-in apps.
- Hybrid processors: power settings are applied to each type of core.
- The current and the new value are shown for every setting. The original is saved and can be restored one by one or all at once.

![Tuning](docs/en/tuning.png)

## PC health

- Temperatures, clocks, voltages, power, fan speeds, SMART and SSD wear, charts.
- Stress test of the processor, graphics card, memory and disks with verified results. Stops on overheating.
- The exact processor temperature and motherboard fan speeds are read through the [PawnIO](https://pawnio.eu) driver. It is installed separately and only on request.

![Stress test](docs/en/stress.png)

## Network

- Latency, jitter and packet loss to the router and to the internet.
- Speed and latency under load (bufferbloat).
- Wi-Fi signal and channel, DNS, NAT, proxy, VPN.

## Running

- Windows 10 and 11, administrator rights. A single `.exe`, no installation.
- No telemetry, ads, autostart or background services.
- Risky settings and BIOS firmware only after confirmation.
- The file is not signed, so SmartScreen may warn. The SHA-256 is attached to the release.

## Building

`build.cmd` → `bin\DriveUP.exe`. Needs only the .NET Framework 4.8 that comes with Windows. Internals: [HANDOFF.md](HANDOFF.md) (Russian).

---

<sub><a href="LICENSE">MIT</a> license © DenHaIz. PawnIO modules © namazso, <a href="src/Pc/PawnIO/COPYING">LGPL-2.1</a>, unchanged. The data in the screenshots is invented.</sub>
