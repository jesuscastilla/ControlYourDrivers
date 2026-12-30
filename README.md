# ControlYourDrivers

Aplicación de escritorio de código libre (**GNU GPLv3**) para **Windows 10 (1809+) y Windows 11** (`x64` y **Windows on ARM64**) construida con **C# / .NET 11 / WinUI 3 (Unpackaged)** que actualiza controladores a la última versión usando el **color de acento de Windows en tiempo real** sobre superficies **Mica** (Win11) y **Desktop Acrylic** (Win10).

> **English summary:** Free and open-source (**GPLv3**) Windows 10/11 (`x64` & `ARM64`) driver updater built with **WinUI 3 + .NET 11**, live Windows accent color theming (Mica / Desktop Acrylic), parallel 5-source driver index scanning, strict `NTAMD64`/`NTARM64` INF validation, automatic Restore Points, backups, native `DiRollbackDriver` rollback, Driver Store cleaner, zero telemetry, and zero background daemons.

---

## Características / Features

- **WinUI 3 nativo con color de acento en vivo:** escucha `UISettings.ColorValuesChanged` y actualiza tarjetas Hero, badges, bordes activos y barra de título en caliente sin reiniciar.
- **8 ecosistemas de índices en paralelo (`IDriverIndexProvider`):**
  1. **Windows Update Agent (`WUA` COM):** controladores automáticos y opcionales.
  2. **Microsoft Update Catalog:** búsqueda HTTP por `Hardware ID` progresivo (tabla real `ctl00_catalogBody_updateMatches`) con fallback automático a ID base y descarga directa de paquetes `.cab`.
  3. **Snappy Driver Installer Origin (`SDIO` — 110 DriverPacks):** descarga automática de los 110 archivos de índice `DP_*.bin` al abrir la app por primera vez vía HTTPS WebSeed, matching headless (`{matcher_print}`) y descarga selectiva por WebSeed o **`MonoTorrent`** en puerto efímero (sin chocar con Hyper-V). Activo solo en `x64`.
  4. **Intel® DSA Oficial (`dsadata.intel.com`):** ZIP oficial diario con `DetectionValues` (comodines `*`), URLs directas `downloadmirror.intel.com` y verificación SHA-1.
  5. **NVIDIA Oficial (`gfwsl.geforce.com`):** consulta WHQL para GPUs GeForce/Studio `VEN_10DE` con conversión exacta WDDM ↔ versión pública NVIDIA.
  6. **Catálogos Oficiales OEM (ASUS / Lenovo / Dell / HP):** soporte de placas base de sobremesa (`Win32_BaseBoard`) y portátiles `x64`/`ARM64` (incluyendo API JSON oficial de ASUS con verificación SHA-256).
  7. **Carpetas locales (`.inf`/`.zip`/`.7z`) e índices JSON abiertos.**
- **Seguridad y Reversión:**
  - Guardia estricta de arquitectura (`NTAMD64` vs `NTARM64`) antes de ejecutar `pnputil`.
  - Cápsulas **Firmware / BIOS UEFI** separadas y **desmarcadas por defecto**.
  - Aviso y enlace oficial para GPUs dedicadas (NVIDIA / AMD / Intel Arc).
  - Punto de Restauración automático (`SRSetRestorePointW`), backups selectivos/completos (`pnputil /export-driver`), reversión rápida nativa (`DiRollbackDriver`) y limpiador de **Windows Driver Store** sin `/force`.
- **Bilingüe en vivo:** Español (`es-ES`) e Inglés (`en-US`).
- **Programas Win32 y Apps UWP / Microsoft Store:** apartado dedicado (`AppsAndUwpPage`) que combina `winget upgrade` (Win32 + `msstore`, incluyendo `--include-unknown` y tablas de destino explícito), inventario de apps UWP/Store con detección de utilidades compañeras de hardware (*Realtek Audio Control*, *Samsung Magician*, *Intel/NVIDIA*) y disparo directo del escaneo nativo de Microsoft Store (`MDM_EnterpriseModernAppManagement_AppManagement01.UpdateScanMethod`).
- **Informes y Diagnóstico:** exportación HTML (inyectando el color de acento actual), JSON, TXT y ZIP de logs.

---

## Esquema de Índices JSON Personalizados / Custom JSON Index Schema

```json
{
  "schemaVersion": 1,
  "indexName": "Mi Indice Comunitario",
  "drivers": [
    {
      "hardwareIds": ["PCI\\VEN_8086&DEV_7A4C"],
      "architecture": "x64",
      "version": "1.2.3.4",
      "driverDate": "2026-10-15",
      "title": "Intel Ethernet Controller",
      "provider": "Intel",
      "isWhql": true,
      "downloadUrl": "https://example.org/drivers/intel-nic.zip",
      "sha256": "0123456789abcdef...",
      "sizeBytes": 4194304
    }
  ]
}
```

Valores admitidos para `architecture`: `"x64"`, `"arm64"`, `"any"`.

---

## Compilación / Build

Requiere **.NET 11 SDK** en Windows 10/11:

```powershell
# Pruebas unitarias (xUnit v3 / Microsoft.Testing.Platform)
dotnet test --solution ControlYourDrivers.sln -c Release -p:Platform=x64

# Publicación portable x64 (Windows App SDK embebido)
dotnet publish src/ControlYourDrivers.App/ControlYourDrivers.App.csproj -c Release -r win-x64 -p:Platform=x64 -o artifacts/win-x64

# Publicación portable ARM64 (Windows on ARM)
dotnet publish src/ControlYourDrivers.App/ControlYourDrivers.App.csproj -c Release -r win-arm64 -p:Platform=ARM64 -o artifacts/win-arm64
```

Para compilar instaladores clásicos con Inno Setup 6:

```powershell
iscc /DArch=x64 installer/ControlYourDrivers.iss
iscc /DArch=arm64 installer/ControlYourDrivers.iss
```

## Autor y Créditos / Author & Credits

Desarrollado por **Jesús Castilla** — [**DiploTech**](https://www.diplotech.es) (`https://www.diplotech.es`).

## Licencia / License

Distribuido bajo licencia **GNU General Public License v3.0 (GPLv3)**. Ver [LICENSE](LICENSE).
