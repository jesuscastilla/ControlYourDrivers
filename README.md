<div align="center">
  <img src="src/ControlYourDrivers.App/Assets/AppIcon.png" alt="Icono de ControlYourDrivers" width="132" />
  <h1>ControlYourDrivers</h1>
  <p><strong>Controla los controladores de Windows desde una sola aplicación.</strong></p>
  <p>Proyecto de <strong>DiploTech</strong> · Jesús Castilla</p>
  <p>
    <img alt=".NET 11" src="https://img.shields.io/badge/.NET-11-512BD4?logo=dotnet&logoColor=white" />
    <img alt="WinUI 3" src="https://img.shields.io/badge/WinUI-3-0078D4?logo=windows&logoColor=white" />
    <img alt="Windows x64 y ARM64" src="https://img.shields.io/badge/Windows-x64%20%2F%20ARM64-0078D4?logo=windows&logoColor=white" />
    <img alt="GPLv3" src="https://img.shields.io/badge/licencia-GPLv3-green.svg" />
  </p>
</div>

ControlYourDrivers es una aplicación de escritorio para buscar, comparar, instalar y administrar controladores en Windows. Reúne fuentes de Microsoft y fabricantes, comprueba la arquitectura de los archivos INF y ofrece herramientas para crear copias de seguridad y revertir cambios.

La interfaz está disponible en español e inglés, adapta su color al acento de Windows y usa Mica en Windows 11 o Acrylic en Windows 10.

## Funciones

- **Búsqueda en varias fuentes:** Windows Update, Microsoft Update Catalog, índices de Snappy Driver Installer Origin (SDIO), Intel DSA, NVIDIA y catálogos de fabricantes como ASUS, Lenovo, Dell y HP.
- **Validación de compatibilidad:** comprueba los identificadores de hardware y la arquitectura `x64` o `ARM64` indicada por el INF antes de instalar.
- **Administración de controladores:** punto de restauración, exportación de copias de seguridad, instalación, rollback nativo de Windows y limpieza del Driver Store.
- **Programas y aplicaciones:** consulta de actualizaciones Win32 mediante WinGet, inventario de apps UWP/Store y acceso al escaneo nativo de Microsoft Store.
- **Navaja Suiza DiploTech (Todo en 1):** 22 herramientas universales de mantenimiento y reparación (Mantenimiento Integral en 4 fases, pack de respaldo pre-reparación, `cleanmgr /sagerun:64`, temporales/CrashDumps/WER/D3DSCache, cuarentena reversible con manifiesto y restaurador, auditoría de archivos grandes y OneDrive, `DISM`, `SFC`, reset de Windows Update, SMART, `TRIM`/`defrag`, `CHKDSK`, `pagefile.sys`, compactación WSL `ext4.vhdx`, PnP fantasma seguros, tareas huérfanas y `Run` rotos, reinicio de red/DNS, saneamiento de `PATH`/`JAVA_HOME` y cachés dev), consola en vivo con informe `.txt` y soporte de comandos personalizados `.bat`/`.cmd`/`.ps1` y paquetes JSON.
- **Informes:** exportación de diagnósticos en HTML, JSON y TXT, además de paquetes ZIP de logs.
- **Sin telemetría ni servicio residente:** los datos de configuración e historial se guardan localmente. Para buscar controladores, la app se comunica con las fuentes configuradas y puede consultar identificadores de hardware a esos proveedores.

> La instalación, copia de seguridad, reversión y limpieza de controladores requieren permisos de administrador. Windows muestra UAC al abrir la aplicación.

## Compatibilidad

| Elemento | Soporte |
| --- | --- |
| Sistema | Windows 10 (1809 o posterior) y Windows 11 |
| Arquitecturas | x64 y ARM64 |
| Tecnología | C#, .NET 11 y WinUI 3 |
| Idiomas de la app | Español e inglés |
| Licencia | GNU GPLv3 |

El proveedor SDIO está habilitado únicamente en x64. La disponibilidad de controladores depende del hardware, de la arquitectura y de las fuentes consultadas.

## Empezar

### Requisitos para compilar

- Windows 10/11.
- .NET 11 SDK.
- Windows SDK y las herramientas de WinUI 3; Visual Studio es opcional si compilas desde la CLI.
- Inno Setup 6 solo para generar el instalador EXE.

Clona o descarga este repositorio y ejecuta:

```powershell
dotnet restore ControlYourDrivers.sln
dotnet build src/ControlYourDrivers.App/ControlYourDrivers.App.csproj -c Release -p:Platform=x64
```

### Publicación local

Los siguientes comandos generan carpetas autocontenidas para Windows x64 y Windows ARM64:

```powershell
dotnet publish src/ControlYourDrivers.App/ControlYourDrivers.App.csproj `
  -c Release -r win-x64 -p:Platform=x64 -p:SelfContained=true -o artifacts/win-x64

dotnet publish src/ControlYourDrivers.App/ControlYourDrivers.App.csproj `
  -c Release -r win-arm64 -p:Platform=ARM64 -p:SelfContained=true -o artifacts/win-arm64
```

Para crear un instalador con Inno Setup 6:

```powershell
iscc /DArch=x64 /DAppVersion=1.0.0 installer/ControlYourDrivers.iss
iscc /DArch=arm64 /DAppVersion=1.0.0 installer/ControlYourDrivers.iss
```

Los instaladores aparecen en `dist/`. Estos comandos de desarrollo **no firman** los ejecutables y no producen un instalador listo para Microsoft Store.

Para ejecutar las pruebas xUnit:

```powershell
dotnet test --solution ControlYourDrivers.sln -c Release -p:Platform=x64
```

## Publicar en Microsoft Store

### Formato preparado: instalador EXE

La aplicación necesita permisos de administrador para instalar y revertir controladores. La vía preparada aquí es enviar instaladores **EXE/MSI en Partner Center**; Microsoft acepta este formato y permite un aviso UAC durante la instalación. El instalador debe ejecutarse en silencio, ser autónomo y estar firmado con un certificado de firma de código cuya cadena llegue a una CA del Microsoft Trusted Root Program. La certificación final también revisa cómo se comporta la app cuando solicita elevación.

El script [`installer/Build-StoreInstaller.ps1`](installer/Build-StoreInstaller.ps1) publica las dos arquitecturas como apps autocontenidas, firma todos los archivos PE y genera los instaladores. La certificación y publicación final siguen dependiendo de Microsoft.

### 1. Prepara la firma

Obtén un certificado de firma de código válido para distribuir aplicaciones Windows. La cadena debe llegar a una autoridad certificadora del [Microsoft Trusted Root Program](https://learn.microsoft.com/windows/apps/publish/publish-your-app/msi/app-package-requirements). El certificado tiene que permitir la firma de código y conservar su clave privada.

Importa el `.pfx` en el almacén del usuario actual. PowerShell te pide la contraseña sin guardarla en el repositorio:

```powershell
$certPassword = Read-Host 'Contraseña del certificado PFX' -AsSecureString
Import-PfxCertificate `
  -FilePath 'C:\ruta\al\certificado.pfx' `
  -CertStoreLocation Cert:\CurrentUser\My `
  -Password $certPassword
```

Localiza el thumbprint del certificado que tiene la clave privada:

```powershell
Get-ChildItem Cert:\CurrentUser\My |
  Where-Object HasPrivateKey |
  Select-Object Subject, Thumbprint, NotAfter
```

No subas el `.pfx` ni su contraseña al repositorio ni a un artefacto de compilación. El script firma usando el almacén de certificados y no exporta la clave.

### 2. Genera los instaladores firmados

Desde la raíz del repositorio, ejecuta el script con la versión y el thumbprint:

```powershell
.\installer\Build-StoreInstaller.ps1 `
  -Version '1.0.0' `
  -CertificateThumbprint 'THUMBPRINT_DE_40_CARACTERES'
```

El script publica `win-x64` y `win-arm64`, firma y verifica todos los ejecutables y bibliotecas PE, y crea estos instaladores en `dist/`:

- `ControlYourDrivers-Setup-x64-v1.0.0.exe`
- `ControlYourDrivers-Setup-arm64-v1.0.0.exe`

Actualiza la versión en cada publicación. El equipo necesita .NET 11 SDK, Windows SDK (para `signtool.exe`) e Inno Setup 6.

### 3. Publica los archivos en una URL estable

Descarga ambos EXE y hospédalos en una URL HTTPS directa y versionada bajo infraestructura o CDN que controles. Por ejemplo:

```text
https://www.diplotech.es/downloads/ControlYourDrivers/1.0.0/ControlYourDrivers-Setup-x64-v1.0.0.exe
https://www.diplotech.es/downloads/ControlYourDrivers/1.0.0/ControlYourDrivers-Setup-arm64-v1.0.0.exe
```

No reemplaces un archivo que ya hayas enviado a certificación. Cada actualización debe usar una URL versionada nueva y sus binarios firmados correspondientes.

### 4. Crea la ficha en Partner Center

1. Registra una cuenta de desarrollador en [Partner Center](https://partner.microsoft.com/dashboard) con los datos legales reales de la persona o empresa que publica.
2. Reserva el nombre **ControlYourDrivers** y crea el producto de tipo **EXE/MSI**.
3. En **Packages**, añade un paquete para `x64` y otro para `arm64`, con sus URL HTTPS correspondientes.
4. Indica los parámetros de instalación silenciosa de Inno Setup: `/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP-`.
5. Completa disponibilidad, categoría, clasificación por edades y requisitos del sistema.
6. Prepara la ficha en español e inglés, añade capturas reales de la app, información de soporte y una política de privacidad pública.
7. Guarda el borrador y envíalo a certificación. Revisa el informe de Microsoft y corrige cualquier requisito que señale.

Consulta también la guía de [creación de envíos EXE/MSI](https://learn.microsoft.com/windows/apps/publish/publish-your-app/msi/create-app-submission), los [requisitos del instalador](https://learn.microsoft.com/windows/apps/publish/publish-your-app/msi/app-package-requirements) y el flujo para [cargar paquetes](https://learn.microsoft.com/windows/apps/publish/publish-your-app/msi/upload-app-packages).

Microsoft exige que el instalador de tipo EXE sea autónomo y no descargue componentes durante la instalación. El instalador de este proyecto incluye los archivos publicados por .NET. Las consultas de índices y descargas de controladores se realizan desde la aplicación después de instalarla.

### Nota sobre MSIX

El proyecto usa WinUI 3 **unpackaged** y no genera actualmente un paquete MSIX. Convertirlo a MSIX requiere una identidad de paquete y el permiso restringido `allowElevation`, porque el ejecutable solicita elevación. Microsoft revisa esa capacidad con criterios estrictos; antes de invertir en la conversión, consulta el procedimiento y solicita preaprobación a `reportapp@microsoft.com` como indica la [documentación de capacidades restringidas](https://learn.microsoft.com/windows/apps/package-and-deploy/app-capability-declarations#elevation). Si se aprueba, el empaquetado MSIX de un solo proyecto se describe en [Package your app using single-project MSIX](https://learn.microsoft.com/windows/apps/windows-app-sdk/single-project-msix).

## Índice JSON personalizado

La app acepta índices JSON comunitarios con este formato:

```json
{
  "schemaVersion": 1,
  "indexName": "Mi índice",
  "drivers": [
    {
      "hardwareIds": ["PCI\\VEN_8086&DEV_7A4C"],
      "architecture": "x64",
      "version": "1.2.3.4",
      "driverDate": "2026-10-15",
      "title": "Controlador Ethernet",
      "provider": "Fabricante",
      "isWhql": true,
      "downloadUrl": "https://example.org/driver.zip",
      "sha256": "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef",
      "sizeBytes": 4194304
    }
  ]
}
```

`architecture` admite `x64`, `arm64` o `any`. Usa fuentes de confianza y publica hashes SHA-256 correctos para los archivos.

## Empresa y créditos

**DiploTech — Jesús Castilla** · [diplotech.es](https://www.diplotech.es)

## Licencia

ControlYourDrivers se distribuye bajo **GNU General Public License v3.0 o posterior**. Consulta [LICENSE](LICENSE).
