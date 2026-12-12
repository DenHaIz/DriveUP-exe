<p align="center"><img src="docs/logo.png" width="96" alt="DriveUP"></p>

<h1 align="center">DriveUP</h1>

<p align="center">Драйверы и настройка Windows в одном exe.<br>Drivers and Windows tuning in one exe.</p>

## Русский

- **Обновления** — драйверы из Windows Update одной кнопкой; новее на сайтах NVIDIA, Intel, Lenovo, Asus, HP, Dell (с проверкой подписи производителя и контрольной суммы, где её даёт производитель) и в каталоге Microsoft Update — отметьте несколько, скачайте очередью и установите разом на «Установке»; для AMD — ссылка на страницу драйвера; недостающие Visual C++, .NET и DirectX 9. Обновления BIOS не отмечаются сами и ставятся только с подтверждением и от сети. Если Windows Update не отвечает, проверка заканчивается через 4 минуты, а зависшее скачивание или установка — через полчаса без движения, с понятной ошибкой. Если драйвер ставится 10 минут без движения, установку можно прервать кнопкой «Прервать установку» — и на «Обновлениях», и на «Установке». Драйверы и компоненты ставятся для всего компьютера; на ноутбуках с Windows на ARM (Snapdragon) предлагаются только подходящие им драйверы и компоненты.
- **Устройства** — все устройства, их драйверы и ошибки; драйвер для неизвестного устройства — из каталога Microsoft.
- **Установка** — перетащите папку, `.inf`, `.zip` или `.cab`.
- **Резервные копии** — сохранить драйверы и вернуть их после переустановки Windows.
- **Оптимизация** — режимы «Игры», «Работа» и «Тишина» под ваш компьютер; видно, что меняется и почему, рискованное — только с вашего согласия, любую настройку можно вернуть. Замер системы «до/после» — по желанию. Видна вся автозагрузка: незнакомые DriveUP программы — без галочки и только с вашего подтверждения. Настройки и удаление предустановленных приложений применяются ко всем пользователям компьютера (и к новым учётным записям); «Вернуть» возвращает каждому его прежние значения.
- **Проверка сети** — отдельная кнопка на «Оптимизации»: задержка до роутера и до интернета (с графиком), разброс и потери, сигнал и канал Wi-Fi, скорость и рост задержки под нагрузкой (bufferbloat), DNS, IPv6, доступность популярных сервисов, настройки сетевой карты и Windows, драйвер (замечание — только если найдена версия новее), обрывы связи за неделю по журналу Windows, ошибки и отброшенные пакеты карты, программы, которые засоряют сеть повторными отправками, NAT/CGNAT. При наведении — подсказка в цветах приложения, по клику — подробное объяснение, нормы и решения с командами для администратора. Понятные выводы и проверенные исправления (энергосбережение Ethernet/Wi-Fi, «ускорители» вроде SmartByte, сбитые настройки TCP, медленный DNS, сломанный IPv6, фоновые загрузки обновлений) — только отмеченные вами и с возвратом. Режимы оптимизации сеть не трогают.
- Перед изменениями — точка восстановления Windows; если защита системы выключена, DriveUP предложит её включить.

Скачайте `DriveUP.exe` в [Releases](https://github.com/DenHaIz/DriveUP-exe/releases) и запустите. Установка не нужна, нужны права администратора. Настройки (`DriveUP.ini`) и журнал (`DriveUP.log`) хранятся рядом с exe — программу можно носить на флешке. На компьютере одновременно открыта одна копия DriveUP (даже если вошли несколько пользователей). С версии 1.4 программа одна: настройки и изменения прежнего `DriveUP_Pro.exe` подхватываются сами.

## English

- **Updates** — drivers from Windows Update in one click; newer ones on the NVIDIA, Intel, Lenovo, Asus, HP and Dell sites (the vendor's signature checked, and the checksum where the vendor publishes one) and in the Microsoft Update Catalog — tick several, download them in a queue and install them together on the Install tab; for AMD, a link to the driver page; missing Visual C++, .NET and DirectX 9. BIOS updates are never ticked by default and install only after a confirmation, on mains power. If Windows Update does not answer, the check ends after 4 minutes, and a download or install that stops moving ends after half an hour, with a clear error. A driver install that has not moved for 10 minutes can be stopped with the "Stop the install" button, on both the Updates and the Install tab. Drivers and components install for the whole computer; on Windows on ARM laptops (Snapdragon) only drivers and components made for them are offered.
- **Devices** — every device, its driver and its errors; a driver for an unknown device from the Microsoft catalog.
- **Install** — drop a folder, `.inf`, `.zip` or `.cab`.
- **Backups** — save drivers and bring them back after reinstalling Windows.
- **Tuning** — Games, Work and Quiet modes fitted to your computer; you see what changes and why, anything risky needs your yes, and every setting can be returned. Before/after measuring is optional. Every startup program is listed: ones DriveUP does not know are never ticked and need your confirmation. Settings and the removal of preinstalled apps apply to every user of the computer (and to new accounts); Return gives each user their own old values back.
- **Check network** — a separate button on the Tuning tab: delay to the router and to the internet (with a chart), jitter and loss, Wi-Fi signal and channel, speed and how much the delay grows under load (bufferbloat), DNS, IPv6, popular services, network card and Windows settings, the driver (flagged only when a newer one is found), connection drops over the week from Windows' log, card errors and dropped packets, programs that flood the network with resends, NAT/CGNAT. Hover a row for a card in the app's colours, click it for the full explanation, the norms and fixes with admin commands. Plain conclusions and proven fixes (Ethernet/Wi-Fi power saving, "boosters" such as SmartByte, broken TCP settings, slow DNS, broken IPv6, background update downloads) — only the ones you tick, each can be returned. The tuning modes never touch the network.
- A Windows restore point before any change; if System Protection is off, DriveUP offers to turn it on.

Download `DriveUP.exe` from [Releases](https://github.com/DenHaIz/DriveUP-exe/releases) and run it. No install needed, administrator rights required. Settings (`DriveUP.ini`) and the journal (`DriveUP.log`) live next to the exe, so it travels on a USB stick. One copy of DriveUP runs on a computer at a time (even with several users signed in). Since 1.4 there is a single edition: settings and changes made by the former `DriveUP_Pro.exe` are picked up automatically.

## Build · Сборка

`build.cmd` → `bin\DriveUP.exe` (.NET Framework 4.8, built into Windows). Developer notes: [HANDOFF.md](HANDOFF.md).

## License · Лицензия

[MIT](LICENSE) © DenHaIz
