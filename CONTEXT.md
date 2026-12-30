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
