# PocketDiag 1.0.0

"You don't need to carry an ambulance around to save your PC. Sometimes, a first-aid kit is enough."

"Не обязательно таскать с собой машину скорой помощи, чтобы спасти компьютер. Иногда достаточно аптечки."

[English](#english) · [Русский](#русский)

## English

PocketDiag is a lightweight, portable Windows x64 diagnostic utility for hardware, storage and system health. It includes a graphical interface and a console mode designed for the Windows Recovery Environment (WinRE).

### Features

- Quick system diagnostics and hardware information.
- Disk, partition and volume information, SMART and NVMe health metrics.
- Windows event logs, storage errors and boot configuration information.
- CPU and RAM monitoring, GPU sensors where supported.
- Battery charge and capacity information.
- Network configuration and IPv4 ping.
- System file integrity verification (`SFC /verifyonly`).
- TXT and JSON reports, plus command-line support.

### Download and usage

Download the Russian or English executable from [Releases](../../releases). Both builds are standalone and require no separate .NET installation.

- **Windows:** run the executable and press F5 to start quick diagnostics.
- **WinRE:** copy the executable to a USB drive, identify its drive letter in the recovery command prompt and launch it. Select the Windows installation before reading its logs.

See the [English quick start guide](docs/QuickStart-EN.txt) for details.

### Compatibility and limitations

Version 1.0.0 has been tested on Windows 11 x64. Compatibility with standard WinRE and Windows 10 has not yet been confirmed for this release. Executables are unsigned.

Quick diagnostics are read-only. PocketDiag does not repair Windows, modify partitions or boot settings, or perform stress tests. SFC verification requires administrator privileges and explicit confirmation. Back up important data before checking a potentially failing drive. Sensor and SMART availability depends on hardware and drivers; missing readings do not imply normal health. Review reports before sharing them.

### Build from source

Requires Windows x64, PowerShell 7.3+, the .NET SDK specified in `global.json`, Visual Studio Build Tools with the x64 C++ toolchain and Windows SDK.

```powershell
.\scripts\build.ps1
.\scripts\build-en.ps1
```

See [BUILD.md](BUILD.md) for build and test instructions. Use `PocketDiag.exe --help` for command-line options.

### License

[MIT](LICENSE) · [.NET license](docs/dotnet/LICENSE.TXT) · [Third-party notices](docs/dotnet/THIRD-PARTY-NOTICES.TXT)

---

## Русский

PocketDiag — лёгкая портативная утилита для диагностики оборудования, накопителей и состояния Windows x64. Включает графический интерфейс и консольный режим, предназначенный для среды восстановления Windows (WinRE).

### Возможности

- Быстрая диагностика системы и сведения об оборудовании.
- Информация о дисках, разделах и томах, показатели SMART и NVMe.
- Журналы Windows, ошибки накопителей и сведения о параметрах загрузки.
- Мониторинг CPU и RAM, датчики GPU при наличии поддержки.
- Информация о заряде и ёмкости аккумулятора.
- Параметры сети и проверка IPv4 через ping.
- Проверка целостности системных файлов (`SFC /verifyonly`).
- Экспорт отчётов в TXT и JSON, поддержка командной строки.

### Скачивание и запуск

Скачайте русскую или английскую сборку в разделе [Releases](../../releases). Обе версии автономны и не требуют отдельной установки .NET.

- **Windows:** запустите EXE и нажмите F5 для быстрой диагностики.
- **WinRE:** скопируйте EXE на флешку, определите её букву в командной строке среды восстановления и запустите программу. Перед чтением журналов выберите нужную установку Windows.

Подробнее — в [краткой инструкции](docs/QuickStart-RU.txt).

### Совместимость и ограничения

Версия 1.0.0 проверена в Windows 11 x64. Совместимость этой версии со штатной WinRE и Windows 10 пока не подтверждена. Исполняемые файлы не имеют цифровой подписи.

Быстрая диагностика работает только на чтение. PocketDiag не ремонтирует Windows, не изменяет разделы и параметры загрузки, не проводит нагрузочные тесты. Проверка SFC требует прав администратора и явного подтверждения. При подозрении на неисправность накопителя сначала сохраните важные данные. Доступность датчиков и SMART зависит от оборудования и драйверов; отсутствие показаний не означает исправность. Перед передачей отчётов другим людям проверьте их содержимое.

### Сборка из исходников

Необходимы Windows x64, PowerShell 7.3+, версия .NET SDK из `global.json`, Visual Studio Build Tools с инструментами C++ для x64 и Windows SDK.

```powershell
.\scripts\build.ps1
.\scripts\build-en.ps1
```

Подробности сборки и тестирования — в [BUILD.md](BUILD.md). Для просмотра параметров командной строки используйте `PocketDiag.exe --help`.

### Лицензия

[MIT](LICENSE) · [Лицензия .NET](docs/dotnet/LICENSE.TXT) · [Уведомления сторонних компонентов](docs/dotnet/THIRD-PARTY-NOTICES.TXT)

<img width="814" height="545" alt="image" src="https://github.com/user-attachments/assets/e803f05a-7ee5-4473-9681-caa943c81dfd" />

<img width="812" height="545" alt="image" src="https://github.com/user-attachments/assets/426d212b-4901-4cb3-abda-01039b08bf9f" />


