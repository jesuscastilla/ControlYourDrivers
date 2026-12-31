# Contexto Técnico Local — ControlYourDrivers

## [30-12-2026] — Estado inicial del proyecto ControlYourDrivers (GPLv3)

- **Tipo:** Arquitectura
- **Cambio:** Implementación inicial de solución .NET 8 LTS (`ControlYourDrivers.sln`) compuesta por `ControlYourDrivers.Core` (enumeración PnP, 5 proveedores paralelos de índices, validación estricta `NTAMD64`/`NTARM64`, backup, rollback `DiRollbackDriver`, limpiador de Driver Store, exportador HTML/JSON/TXT, comprobador de releases GitHub sin telemetría), `ControlYourDrivers.App` (WinUI 3 Unpackaged con `WindowsAppSDKSelfContained=true`, `Mica`/`DesktopAcrylic`, `UISettings.ColorValuesChanged` en vivo y localización ES/EN instantánea), `ControlYourDrivers.Tests` (xUnit), script Inno Setup y workflow GitHub Actions para `win-x64` y `win-arm64`.
- **Impacto:** Repositorio completo `G:\ControlYourDrivers\` (independiente de cualquier otro workspace).

## [30-12-2026] — Expansión a 8 ecosistemas de índices, descargas 100% viables y auto-bootstrap SDIO

- **Tipo:** API / Dependencia / Arquitectura
- **Cambio:** Corregido el ID real de tabla de Microsoft Update Catalog (`ctl00_catalogBody_updateMatches` + fallback a ID base), eliminados falsos positivos de dispositivos virtuales sin `.inf` (`ConfigManagerErrorCode == 0`) y deshabilitados (`22`), ampliado `DriverStoreCleanerService` con `pnputil /enum-devices /drivers`, añadidos proveedores oficiales `IntelDsaProvider`, `NvidiaOfficialProvider` y soporte ASUS (`GetPDDrivers` + `Win32_BaseBoard`) en `OemCatalogProvider`, integrado `MonoTorrent 3.0.2` (puerto efímero `0`) + descarga automática en primer arranque de los 110 índices `DP_*.bin` de SDIO por HTTPS WebSeed y parsing real de `{matcher_print}`.
- **Impacto:** `ControlYourDrivers.Core`, `ControlYourDrivers.App` y `ControlYourDrivers.Tests`.

## [30-12-2026] — Apartado de Programas Win32 (WinGet) y Apps UWP (Microsoft Store)

- **Tipo:** Vista / API
- **Cambio:** Añadidos modelos `SoftwarePackageModels.cs` y servicio `SoftwareUpdateService.cs` (parser multilenguaje/multitabla de `winget upgrade` con soporte de `msstore`, `--include-unknown`, `--include-pinned` y destino explícito, inventario Store/UWP vía `Windows.Management.Deployment.PackageManager`, detección de utilidades compañeras de hardware y disparo de `UpdateScanMethod` en `MDM_EnterpriseModernAppManagement_AppManagement01`), integrada vista `AppsAndUwpPage` en `NavigationView` con `InfoBadge` de acento en vivo y traducciones ES/EN.
- **Impacto:** `ControlYourDrivers.Core`, `ControlYourDrivers.App` y `ControlYourDrivers.Tests`.

## [30-12-2026] — Actualización de toda la solución a .NET 11 (`net11.0-windows10.0.19041.0`)

- **Tipo:** Dependencia / Configuración / Arquitectura
- **Cambio:** Migrados `ControlYourDrivers.Core`, `ControlYourDrivers.App` y `ControlYourDrivers.Tests` de `net8.0-windows10.0.19041.0` a `net11.0-windows10.0.19041.0`, añadido `global.json` con runner `Microsoft.Testing.Platform`, actualizados `System.Management 11.0.1`, `xunit.v3 4.0.4`, `xunit.runner.visualstudio 4.0.2` y `Microsoft.NET.Test.Sdk 18.13.0`, reemplazada la verificación Authenticode obsoleta `X509Certificate.CreateFromSignedFile` (`SYSLIB0057`) por P/Invoke nativo `CryptQueryObject` (`crypt32.dll`), migradas las propiedades `[ObservableProperty]` de WinUI 3 a propiedades parciales C# compatibles con CsWinRT/AOT (`MVVMTK0045` / `CsWinRT1032`) y actualizado el workflow CI `.github/workflows/build-release.yml` a `.NET 11` (`11.0.x`).
- **Impacto:** `ControlYourDrivers.Core`, `ControlYourDrivers.App`, `ControlYourDrivers.Tests`, `global.json`, `.github/workflows/build-release.yml` y `README.md`.

## [30-12-2026] — Barras de progreso determinadas, supresión post-actualización, ajuste BIOS/Firmware y créditos DiploTech

- **Tipo:** Vista / API / Arquitectura
- **Cambio:** Cableado `IProgress<OperationProgress>` en `DriverUpdateOrchestrator`, `DriverInstallerService`, `SoftwareUpdateService`, `AppStateService` y las vistas `DashboardPage`, `DriversPage`, `AppsAndUwpPage` y `SettingsPage` con `ProgressBar` visible y porcentaje en vivo; añadida actualización inmediata del estado en memoria (`ApplyInstallReport`) y supresión persistente por historial (`IsCandidateAlreadyInstalled`) con reactivación automática tras rollback en `DriverRollbackService`; restringido el fallback sin `SUBSYS` en `MicrosoftCatalogProvider` a dispositivos con error; corregido el filtro/inspector de Firmware/BIOS sin candidato y añadido guardado/extracción segura de archivos manuales de BIOS (`IsManualBiosArchive`) en `Downloads\ControlYourDrivers-BIOS\`; añadidos créditos **DiploTech — Jesús Castilla** y enlace clicable a `https://www.diplotech.es` en `SettingsPage`, `MainWindow.PaneFooter` y `README.md`.
- **Impacto:** `ControlYourDrivers.Core`, `ControlYourDrivers.App`, `ControlYourDrivers.Tests` y `README.md`.

## [31-12-2026] — Corrección de descargas SDIO (layout nativo `_DP_*.bin`, torrent híbrido v1+v2 y filtrado de flags)

- **Tipo:** API / Arquitectura
- **Cambio:** Migrado `SdioHeadlessProvider` al layout nativo online de SDIO (`drpdir drivers` + `indexes\SDIO\_DP_*.bin`, sin `stub_drivers` ni truncado de nombres de paquete), añadido `LoadTorrentCompat` para cargar el torrent híbrido BEP-52 `SDIO_Update.torrent` en `MonoTorrent 3.0.2` conservando el `InfoHash` SHA-1 v1 auténtico, filtrado de flags hexadecimales `WORSE_MATCH`/`INVALID`/`OLDER`/`DUP` en `{matcher_print}`, validación real de cabecera `.7z` (`IsValidFullSevenZipPack` en lugar de `> 64 KB`), fallback de extracción con `tar.exe`, limpieza garantizada de `p2p-*`/`.part` y reutilización por lote + instalación de `.inf` exacto en `DriverInstallerService`.
- **Impacto:** `ControlYourDrivers.Core` y `ControlYourDrivers.Tests`.

## [31-12-2026] — Barra de título `DiploTech | jesuscastilla`, progreso global y vinculación PnP real (`ForceBind`)

- **Tipo:** Vista / API / Arquitectura
- **Cambio:** Añadidos badge `"DiploTech | jesuscastilla"` y acceso directo clicable `diplotech.es` (fuera de `SetTitleBar` para evitar captura de clics) en `MainWindow.xaml`, enlace adicional en `DashboardPage`, créditos actualizados en `LocalizationService` e instalador Inno Setup (`ControlYourDrivers.iss`); creado banner global de progreso en `MainWindow` (`AppStateService.BeginGlobalOperation`/`ReportGlobalProgress`/`EndGlobalOperation`), pistas de alto contraste (`8 px`) en todas las vistas y botón `"Actualizar seleccionados"` en `DriversPage`; añadidos `NewDevInterop.ForceBindDriverToHardwareId` (`UpdateDriverForPlugAndPlayDevicesW`), `PnpDeviceEnumerator.TryQueryLiveDriverVersion`, selección exacta de `.inf` excluyendo `Special Configs`/`Disable`, ejecución directa de instaladores NVIDIA `.exe` y soporte `AsusSetup.ini`/`Setup*.exe` firmados en `DriverInstallerService`.
- **Impacto:** `ControlYourDrivers.Core`, `ControlYourDrivers.App`, `ControlYourDrivers.Tests` e `installer/ControlYourDrivers.iss`.

## [31-12-2026] — Navaja Suiza DiploTech (22 herramientas universales + comandos personalizados `.bat`/`.ps1`)

- **Tipo:** Vista / API / Arquitectura
- **Cambio:** Añadidos modelos `TechnicianModels.cs`, persistencia de `custom-commands.json` y carpetas `TechnicianBackups`/`Quarantine`/`TechnicianReports` en `SettingsAndHistoryStore`, `ProcessRunner.RunStreamingAsync` con limpieza UTF-16 (`\0`), codificación OEM española, extracción de `%` y cierre de `stdin` para `.bat` con `pause`, y servicio `TechnicianSwissKnifeService` con 22 herramientas generalizadas (Mantenimiento Integral 4 fases, Pack de Respaldo Paso 0, `cleanmgr /sagerun:64`, temporales/CrashDumps/WER/D3DSCache, cuarentena reversible con manifiesto y restaurador, auditoría OneDrive/archivos grandes, `DISM`/`SFC`/`WU reset`, SMART, `TRIM`/`defrag`, `CHKDSK`, `pagefile.sys`, compactación WSL `ext4.vhdx`, PnP fantasma seguros, tareas/Run huérfanos, red/DNS, saneamiento `PATH`/`JAVA_HOME` `REG_EXPAND_SZ` + `WM_SETTINGCHANGE`, cachés dev) e importación/exportación JSON de comandos personalizados. Integrada vista `SwissKnifePage` con modo Simulación, consola en vivo, informe `.txt` y entrada en `NavigationView`.
- **Impacto:** `ControlYourDrivers.Core`, `ControlYourDrivers.App`, `ControlYourDrivers.Tests` y `README.md`.

## [31-12-2026] — Preparación de publicación Microsoft Store (EXE firmado)

- **Tipo:** Configuración / Distribución / Documentación
- **Cambio:** Publicación autocontenida para x64 y ARM64, versión del instalador derivada de tags `v*`, script local `installer/Build-StoreInstaller.ps1` para firmar y verificar todos los PE con certificado del almacén de usuario, protección `.pfx`/`.p12` en `.gitignore`, metadatos `Company`/`Authors` alineados con DiploTech y Jesús Castilla, y README con pasos de Partner Center y requisitos de firma/URLs.
- **Impacto:** `.github/workflows/build-release.yml`, `installer/Build-StoreInstaller.ps1`, `Directory.Build.props`, `.gitignore` y `README.md`.
