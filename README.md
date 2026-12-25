<p align="center"><img src="docs/logo.png" width="96" alt="DriveUP"></p>

<h1 align="center">DriveUP</h1>

<p align="center">
Драйверы, настройка и проверка Windows в одном файле<br>
Drivers, tuning and health checks for Windows in a single file
</p>

<p align="center">
<a href="https://github.com/DenHaIz/DriveUP-exe/releases/latest"><b>Скачать · Download</b></a>
&nbsp;·&nbsp; <a href="#русский">Русский</a>
&nbsp;·&nbsp; <a href="#english">English</a>
</p>

---

## Русский

![Обновления драйверов](docs/ru/updates.png)

- **Обновления** — драйверы из Windows Update, с сайтов NVIDIA, Intel, Lenovo, ASUS, HP, Dell и из каталога Microsoft. Недостающие Visual C++, .NET и DirectX.
- **Установка и резервные копии** — перетащите папку, `.inf`, `.zip` или `.cab`. Драйверы можно сохранить и вернуть после переустановки Windows.
- **Оптимизация** — режимы «Игры», «Работа» и «Тишина». Видно, что изменится и зачем; любую настройку можно вернуть.
- **Проверка сети** — задержка, потери, скорость, Wi-Fi и DNS, с понятными выводами.
- **Состояние ПК** — характеристики, живые датчики и стресс-тест процессора, видеокарты, памяти и дисков.

| Оптимизация | Проверка сети |
|:---:|:---:|
| [![Оптимизация](docs/ru/tuning.png)](docs/ru/tuning.png) | [![Проверка сети](docs/ru/network.png)](docs/ru/network.png) |
| **Состояние ПК** | **Стресс-тест** |
| [![Состояние ПК](docs/ru/health.png)](docs/ru/health.png) | [![Стресс-тест](docs/ru/stress.png)](docs/ru/stress.png) |

**Безопасность.** Подписи скачанных драйверов проверяются. Рискованные настройки, прошивки BIOS и драйвер датчиков — только с вашего согласия. Любую работу можно прервать. Нет рекламы, телеметрии, автозапуска и фоновых служб.

**Запуск.** Скачайте `DriveUP.exe` и откройте: установка не нужна, нужны права администратора. Windows 10 и 11. Файл не подписан, поэтому Windows может предупредить о неизвестном издателе; контрольная сумма лежит рядом, в релизе.

---

## English

![Driver updates](docs/en/updates.png)

- **Updates** — drivers from Windows Update, the NVIDIA, Intel, Lenovo, ASUS, HP and Dell sites and the Microsoft catalog. Missing Visual C++, .NET and DirectX.
- **Install and backups** — drop a folder, `.inf`, `.zip` or `.cab`. Save your drivers and bring them back after reinstalling Windows.
- **Tuning** — Games, Work and Quiet modes. You see what changes and why; every setting can be returned.
- **Network check** — delay, loss, speed, Wi-Fi and DNS, with plain conclusions.
- **PC health** — specifications, live sensors and a stress test of the processor, graphics card, memory and disks.

| Tuning | Network check |
|:---:|:---:|
| [![Tuning](docs/en/tuning.png)](docs/en/tuning.png) | [![Network check](docs/en/network.png)](docs/en/network.png) |
| **PC health** | **Stress test** |
| [![PC health](docs/en/health.png)](docs/en/health.png) | [![Stress test](docs/en/stress.png)](docs/en/stress.png) |

**Safety.** The signatures of downloaded drivers are checked. Risky settings, BIOS firmware and the sensor driver need your consent. Any job can be stopped. No ads, telemetry, autostart or background services.

**Run.** Download `DriveUP.exe` and open it: nothing to install, administrator rights required. Windows 10 and 11. The file is not signed, so Windows may warn about an unknown publisher; its checksum is next to it in the release.

---

**Сборка · Build:** `build.cmd` → `bin\DriveUP.exe` (.NET Framework 4.8, встроен в Windows · built into Windows). Заметки разработчика · Developer notes: [HANDOFF.md](HANDOFF.md)

**Лицензия · License:** [MIT](LICENSE) © DenHaIz. Модули датчиков · Sensor modules: [PawnIO](https://pawnio.eu), [LGPL-2.1](src/Pc/PawnIO/COPYING) © namazso, без изменений · unchanged.

На снимках — вымышленный компьютер. The screenshots show an invented computer.
