# Universal Converter

Offline-first Windows 11 x64 desktop converter. Conversion runs locally on your PC.

## Phase 1 status

The initial foundation includes a WPF desktop shell, an extensible conversion-engine registry, a bounded asynchronous job queue, local SQLite settings/history storage, and image conversion using Windows Imaging Component (WIC). The image workflow supports batch input, drag and drop, PNG, JPEG, BMP, GIF and TIFF files, quality selection for JPEG, and optional max dimensions.

Output goes to Pictures\Universal Converter. Existing outputs are preserved by adding a numbered suffix. Unsupported formats are rejected; no server conversion or cloud service is used.

## Build

Requires the .NET 10 SDK and Windows (WPF target).

```powershell
dotnet restore UniversalConverter.sln
dotnet test UniversalConverter.sln -c Release
dotnet publish src/UniversalConverter.App/UniversalConverter.App.csproj -c Release -r win-x64 --self-contained true
```

The Windows Actions workflow builds and tests the solution, publishes a self-contained x64 app, and packages it with Inno Setup. Push a version tag such as `v0.1.0` to publish a GitHub Release.

## Supported functionality

| Category | Implemented formats |
|---|---|
| Images | PNG, JPG/JPEG, BMP, GIF, TIFF |

Only these image formats are implemented in this initial milestone. Animation preservation and RAW/HEIC/AVIF/WebP, video, audio, documents, ebooks, archives and technical formats remain planned. Metadata and profiles may not survive every conversion. Review output for your needs.

## Dependencies and licensing

Image decoding/encoding uses the Windows Imaging Component. Local persistence uses Microsoft.Data.Sqlite (MIT). No third-party image codec is bundled.
