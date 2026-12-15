# Drittanbieterhinweise - Testumgebung

Stand: 2026-11-03. Diese Datei vergibt keine Lizenz für den eigenen Projektcode. Die Fremdkomponenten behalten ihre jeweiligen Lizenzen.

Diese Sammlung begleitet die aktuelle Distribution. Historische Versionen werden nicht rückwirkend bereinigt. Zusätzliche Bedingungen stehen in THIRD-PARTY-TERMS.md.

Microsoft-Windows-Ausnahmen: coreclr.dll, PresentationNative_cor3.dll, wpfgfx_cor3.dll und vcruntime140_cor3.dll unterliegen der .NET Library License; D3DCompiler_47_cor3.dll der Windows SDK License. Originalverträge und lesbare Texte: `licenses/third-party/microsoft/`. Die MIT-Paketdeklaration ersetzt diese Zuordnung nicht.

## NuGet und .NET-Laufzeiten

### Microsoft.Windows.SDK.NET.Ref 10.0.19041.57

- Windows-SDK-Targeting-Pack: [Originalbedingungen](licenses/third-party/microsoft/windows-sdk.html).
- Windows-SDK-Projektion und C#/WinRT-Laufzeit: [MIT-Quelllizenz](licenses/third-party/microsoft/cswinrt-LICENSE.txt).
- Die beiden Runtime-Dateien Microsoft.Windows.SDK.NET.dll und WinRT.Runtime.dll sind versions- und hashgebunden; keine pauschale Freigabe weiterer SDK-Dateien.

### Microsoft.Web.WebView2 1.0.4402.50

- Lizenz: BSD-3-Clause (SDK, einschließlich Drittanbieterhinweisen)
- Copyright: Microsoft Corporation
- Originalnachweise: [LICENSE.txt](licenses/third-party/nuget/Microsoft.Web.WebView2/1.0.4402.50/LICENSE.txt), [NOTICE.txt](licenses/third-party/nuget/Microsoft.Web.WebView2/1.0.4402.50/NOTICE.txt)
- Evergreen Runtime: separat vorhandene Windows-Komponente, nicht Bestandteil des SDK-Redistributables.

### BitFaster.Caching 2.6.1

- Lizenz: MIT
- Copyright laut Paket: Copyright © Alex Peck 2026
- Autoren laut Paket: Alex Peck
- Upstream: https://github.com/bitfaster/BitFaster.Caching
- Lizenztext: [LICENSE](licenses/third-party/nuget/BitFaster.Caching/2.6.1/LICENSE)
- Lizenztext: [PACKAGE-NOTICE.txt](licenses/third-party/nuget/BitFaster.Caching/2.6.1/PACKAGE-NOTICE.txt)

### BouncyCastle.Cryptography 2.7.0

- Lizenz: MIT
- Copyright laut Paket: Copyright © Legion of the Bouncy Castle Inc. 2000-2026
- Autoren laut Paket: Legion of the Bouncy Castle Inc.
- Upstream: https://github.com/bcgit/bc-csharp
- Lizenztext: [LICENSE.md](licenses/third-party/nuget/BouncyCastle.Cryptography/2.7.0/LICENSE.md)
- Lizenztext: [SPDX-MIT.txt](licenses/third-party/nuget/BouncyCastle.Cryptography/2.7.0/SPDX-MIT.txt)
- Lizenztext: [PACKAGE-NOTICE.txt](licenses/third-party/nuget/BouncyCastle.Cryptography/2.7.0/PACKAGE-NOTICE.txt)

### Microsoft.Bcl.Cryptography 9.0.18

- Lizenz: MIT
- Copyright laut Paket: © Microsoft Corporation. All rights reserved.
- Autoren laut Paket: Microsoft
- Upstream: https://github.com/dotnet/runtime
- Lizenztext: [LICENSE.TXT](licenses/third-party/nuget/Microsoft.Bcl.Cryptography/9.0.18/LICENSE.TXT)
- Lizenztext: [THIRD-PARTY-NOTICES.TXT](licenses/third-party/nuget/Microsoft.Bcl.Cryptography/9.0.18/THIRD-PARTY-NOTICES.TXT)
- Lizenztext: [SPDX-MIT.txt](licenses/third-party/nuget/Microsoft.Bcl.Cryptography/9.0.18/SPDX-MIT.txt)
- Lizenztext: [PACKAGE-NOTICE.txt](licenses/third-party/nuget/Microsoft.Bcl.Cryptography/9.0.18/PACKAGE-NOTICE.txt)

### Microsoft.Bcl.TimeProvider 10.0.12

- Lizenz: MIT
- Copyright laut Paket: © Microsoft Corporation. All rights reserved.
- Autoren laut Paket: Microsoft
- Upstream: https://github.com/dotnet/dotnet
- Lizenztext: [THIRD-PARTY-NOTICES.TXT](licenses/third-party/nuget/Microsoft.Bcl.TimeProvider/10.0.12/THIRD-PARTY-NOTICES.TXT)
- Lizenztext: [SPDX-MIT.txt](licenses/third-party/nuget/Microsoft.Bcl.TimeProvider/10.0.12/SPDX-MIT.txt)
- Lizenztext: [PACKAGE-NOTICE.txt](licenses/third-party/nuget/Microsoft.Bcl.TimeProvider/10.0.12/PACKAGE-NOTICE.txt)

### Microsoft.CodeAnalysis.Common 5.9.0

- Lizenz: MIT
- Copyright laut Paket: © Microsoft Corporation. All rights reserved.
- Autoren laut Paket: Microsoft
- Upstream: https://github.com/dotnet/roslyn
- Lizenztext: [ThirdPartyNotices.rtf](licenses/third-party/nuget/Microsoft.CodeAnalysis.Common/5.9.0/ThirdPartyNotices.rtf)
- Lizenztext: [SPDX-MIT.txt](licenses/third-party/nuget/Microsoft.CodeAnalysis.Common/5.9.0/SPDX-MIT.txt)
- Lizenztext: [PACKAGE-NOTICE.txt](licenses/third-party/nuget/Microsoft.CodeAnalysis.Common/5.9.0/PACKAGE-NOTICE.txt)

### Microsoft.CodeAnalysis.CSharp 5.9.0

- Lizenz: MIT
- Copyright laut Paket: © Microsoft Corporation. All rights reserved.
- Autoren laut Paket: Microsoft
- Upstream: https://github.com/dotnet/roslyn
- Lizenztext: [ThirdPartyNotices.rtf](licenses/third-party/nuget/Microsoft.CodeAnalysis.CSharp/5.9.0/ThirdPartyNotices.rtf)
- Lizenztext: [SPDX-MIT.txt](licenses/third-party/nuget/Microsoft.CodeAnalysis.CSharp/5.9.0/SPDX-MIT.txt)
- Lizenztext: [PACKAGE-NOTICE.txt](licenses/third-party/nuget/Microsoft.CodeAnalysis.CSharp/5.9.0/PACKAGE-NOTICE.txt)

### Microsoft.Data.SqlClient 7.1.1

- Lizenz: MIT
- Copyright laut Paket: © Microsoft Corporation. All rights reserved.
- Autoren laut Paket: Microsoft
- Upstream: https://github.com/dotnet/sqlclient
- Lizenztext: [SPDX-MIT.txt](licenses/third-party/nuget/Microsoft.Data.SqlClient/7.1.1/SPDX-MIT.txt)
- Lizenztext: [PACKAGE-NOTICE.txt](licenses/third-party/nuget/Microsoft.Data.SqlClient/7.1.1/PACKAGE-NOTICE.txt)

### Microsoft.Data.SqlClient.Extensions.Abstractions 7.1.1

- Lizenz: MIT
- Copyright laut Paket: © Microsoft Corporation. All rights reserved.
- Autoren laut Paket: Microsoft
- Upstream: https://github.com/dotnet/SqlClient
- Lizenztext: [SPDX-MIT.txt](licenses/third-party/nuget/Microsoft.Data.SqlClient.Extensions.Abstractions/7.1.1/SPDX-MIT.txt)
- Lizenztext: [PACKAGE-NOTICE.txt](licenses/third-party/nuget/Microsoft.Data.SqlClient.Extensions.Abstractions/7.1.1/PACKAGE-NOTICE.txt)

### Microsoft.Data.SqlClient.Internal.Logging 7.1.1

- Lizenz: MIT
- Copyright laut Paket: © Microsoft Corporation. All rights reserved.
- Autoren laut Paket: Microsoft
- Upstream: https://github.com/dotnet/SqlClient
- Lizenztext: [SPDX-MIT.txt](licenses/third-party/nuget/Microsoft.Data.SqlClient.Internal.Logging/7.1.1/SPDX-MIT.txt)
- Lizenztext: [PACKAGE-NOTICE.txt](licenses/third-party/nuget/Microsoft.Data.SqlClient.Internal.Logging/7.1.1/PACKAGE-NOTICE.txt)

### Microsoft.Data.Sqlite 10.0.14

- Lizenz: MIT
- Copyright laut Paket: © Microsoft Corporation. All rights reserved.
- Autoren laut Paket: Microsoft
- Upstream: https://github.com/dotnet/dotnet
- Lizenztext: [SPDX-MIT.txt](licenses/third-party/nuget/Microsoft.Data.Sqlite/10.0.14/SPDX-MIT.txt)
- Lizenztext: [PACKAGE-NOTICE.txt](licenses/third-party/nuget/Microsoft.Data.Sqlite/10.0.14/PACKAGE-NOTICE.txt)

### Microsoft.Data.Sqlite.Core 10.0.14

- Lizenz: MIT
- Copyright laut Paket: © Microsoft Corporation. All rights reserved.
- Autoren laut Paket: Microsoft
- Upstream: https://github.com/dotnet/dotnet
- Lizenztext: [SPDX-MIT.txt](licenses/third-party/nuget/Microsoft.Data.Sqlite.Core/10.0.14/SPDX-MIT.txt)
- Lizenztext: [PACKAGE-NOTICE.txt](licenses/third-party/nuget/Microsoft.Data.Sqlite.Core/10.0.14/PACKAGE-NOTICE.txt)

### Microsoft.Extensions.AmbientMetadata.Application 10.10.0

- Lizenz: MIT
- Copyright laut Paket: © Microsoft Corporation. All rights reserved.
- Autoren laut Paket: Microsoft
- Upstream: https://github.com/dotnet/extensions
- Lizenztext: [SPDX-MIT.txt](licenses/third-party/nuget/Microsoft.Extensions.AmbientMetadata.Application/10.10.0/SPDX-MIT.txt)
- Lizenztext: [PACKAGE-NOTICE.txt](licenses/third-party/nuget/Microsoft.Extensions.AmbientMetadata.Application/10.10.0/PACKAGE-NOTICE.txt)

### Microsoft.Extensions.Caching.Abstractions 9.0.18

- Lizenz: MIT
- Copyright laut Paket: © Microsoft Corporation. All rights reserved.
- Autoren laut Paket: Microsoft
- Upstream: https://github.com/dotnet/runtime
- Lizenztext: [LICENSE.TXT](licenses/third-party/nuget/Microsoft.Extensions.Caching.Abstractions/9.0.18/LICENSE.TXT)
- Lizenztext: [THIRD-PARTY-NOTICES.TXT](licenses/third-party/nuget/Microsoft.Extensions.Caching.Abstractions/9.0.18/THIRD-PARTY-NOTICES.TXT)
- Lizenztext: [SPDX-MIT.txt](licenses/third-party/nuget/Microsoft.Extensions.Caching.Abstractions/9.0.18/SPDX-MIT.txt)
- Lizenztext: [PACKAGE-NOTICE.txt](licenses/third-party/nuget/Microsoft.Extensions.Caching.Abstractions/9.0.18/PACKAGE-NOTICE.txt)

### Microsoft.Extensions.Caching.Memory 9.0.18

- Lizenz: MIT
- Copyright laut Paket: © Microsoft Corporation. All rights reserved.
- Autoren laut Paket: Microsoft
- Upstream: https://github.com/dotnet/runtime
- Lizenztext: [LICENSE.TXT](licenses/third-party/nuget/Microsoft.Extensions.Caching.Memory/9.0.18/LICENSE.TXT)
- Lizenztext: [THIRD-PARTY-NOTICES.TXT](licenses/third-party/nuget/Microsoft.Extensions.Caching.Memory/9.0.18/THIRD-PARTY-NOTICES.TXT)
- Lizenztext: [SPDX-MIT.txt](licenses/third-party/nuget/Microsoft.Extensions.Caching.Memory/9.0.18/SPDX-MIT.txt)
- Lizenztext: [PACKAGE-NOTICE.txt](licenses/third-party/nuget/Microsoft.Extensions.Caching.Memory/9.0.18/PACKAGE-NOTICE.txt)

### Microsoft.Extensions.Compliance.Abstractions 10.10.0

- Lizenz: MIT
- Copyright laut Paket: © Microsoft Corporation. All rights reserved.
- Autoren laut Paket: Microsoft
- Upstream: https://github.com/dotnet/extensions
- Lizenztext: [SPDX-MIT.txt](licenses/third-party/nuget/Microsoft.Extensions.Compliance.Abstractions/10.10.0/SPDX-MIT.txt)
- Lizenztext: [PACKAGE-NOTICE.txt](licenses/third-party/nuget/Microsoft.Extensions.Compliance.Abstractions/10.10.0/PACKAGE-NOTICE.txt)

### Microsoft.Extensions.Configuration 10.0.12

- Lizenz: MIT
- Copyright laut Paket: © Microsoft Corporation. All rights reserved.
- Autoren laut Paket: Microsoft
- Upstream: https://github.com/dotnet/dotnet
- Lizenztext: [THIRD-PARTY-NOTICES.TXT](licenses/third-party/nuget/Microsoft.Extensions.Configuration/10.0.12/THIRD-PARTY-NOTICES.TXT)
- Lizenztext: [SPDX-MIT.txt](licenses/third-party/nuget/Microsoft.Extensions.Configuration/10.0.12/SPDX-MIT.txt)
- Lizenztext: [PACKAGE-NOTICE.txt](licenses/third-party/nuget/Microsoft.Extensions.Configuration/10.0.12/PACKAGE-NOTICE.txt)

### Microsoft.Extensions.Configuration.Abstractions 10.0.12

- Lizenz: MIT
- Copyright laut Paket: © Microsoft Corporation. All rights reserved.
- Autoren laut Paket: Microsoft
- Upstream: https://github.com/dotnet/dotnet
- Lizenztext: [THIRD-PARTY-NOTICES.TXT](licenses/third-party/nuget/Microsoft.Extensions.Configuration.Abstractions/10.0.12/THIRD-PARTY-NOTICES.TXT)
- Lizenztext: [SPDX-MIT.txt](licenses/third-party/nuget/Microsoft.Extensions.Configuration.Abstractions/10.0.12/SPDX-MIT.txt)
- Lizenztext: [PACKAGE-NOTICE.txt](licenses/third-party/nuget/Microsoft.Extensions.Configuration.Abstractions/10.0.12/PACKAGE-NOTICE.txt)

### Microsoft.Extensions.Configuration.Binder 10.0.12

- Lizenz: MIT
- Copyright laut Paket: © Microsoft Corporation. All rights reserved.
- Autoren laut Paket: Microsoft
- Upstream: https://github.com/dotnet/dotnet
- Lizenztext: [THIRD-PARTY-NOTICES.TXT](licenses/third-party/nuget/Microsoft.Extensions.Configuration.Binder/10.0.12/THIRD-PARTY-NOTICES.TXT)
- Lizenztext: [SPDX-MIT.txt](licenses/third-party/nuget/Microsoft.Extensions.Configuration.Binder/10.0.12/SPDX-MIT.txt)
- Lizenztext: [PACKAGE-NOTICE.txt](licenses/third-party/nuget/Microsoft.Extensions.Configuration.Binder/10.0.12/PACKAGE-NOTICE.txt)

### Microsoft.Extensions.DependencyInjection 10.0.12

- Lizenz: MIT
- Copyright laut Paket: © Microsoft Corporation. All rights reserved.
- Autoren laut Paket: Microsoft
- Upstream: https://github.com/dotnet/dotnet
- Lizenztext: [THIRD-PARTY-NOTICES.TXT](licenses/third-party/nuget/Microsoft.Extensions.DependencyInjection/10.0.12/THIRD-PARTY-NOTICES.TXT)
- Lizenztext: [SPDX-MIT.txt](licenses/third-party/nuget/Microsoft.Extensions.DependencyInjection/10.0.12/SPDX-MIT.txt)
- Lizenztext: [PACKAGE-NOTICE.txt](licenses/third-party/nuget/Microsoft.Extensions.DependencyInjection/10.0.12/PACKAGE-NOTICE.txt)

### Microsoft.Extensions.DependencyInjection.Abstractions 10.0.12

- Lizenz: MIT
- Copyright laut Paket: © Microsoft Corporation. All rights reserved.
- Autoren laut Paket: Microsoft
- Upstream: https://github.com/dotnet/dotnet
- Lizenztext: [THIRD-PARTY-NOTICES.TXT](licenses/third-party/nuget/Microsoft.Extensions.DependencyInjection.Abstractions/10.0.12/THIRD-PARTY-NOTICES.TXT)
- Lizenztext: [SPDX-MIT.txt](licenses/third-party/nuget/Microsoft.Extensions.DependencyInjection.Abstractions/10.0.12/SPDX-MIT.txt)
- Lizenztext: [PACKAGE-NOTICE.txt](licenses/third-party/nuget/Microsoft.Extensions.DependencyInjection.Abstractions/10.0.12/PACKAGE-NOTICE.txt)

### Microsoft.Extensions.DependencyInjection.AutoActivation 10.10.0

- Lizenz: MIT
- Copyright laut Paket: © Microsoft Corporation. All rights reserved.
- Autoren laut Paket: Microsoft
- Upstream: https://github.com/dotnet/extensions
- Lizenztext: [SPDX-MIT.txt](licenses/third-party/nuget/Microsoft.Extensions.DependencyInjection.AutoActivation/10.10.0/SPDX-MIT.txt)
- Lizenztext: [PACKAGE-NOTICE.txt](licenses/third-party/nuget/Microsoft.Extensions.DependencyInjection.AutoActivation/10.10.0/PACKAGE-NOTICE.txt)

### Microsoft.Extensions.Diagnostics 10.0.12

- Lizenz: MIT
- Copyright laut Paket: © Microsoft Corporation. All rights reserved.
- Autoren laut Paket: Microsoft
- Upstream: https://github.com/dotnet/dotnet
- Lizenztext: [THIRD-PARTY-NOTICES.TXT](licenses/third-party/nuget/Microsoft.Extensions.Diagnostics/10.0.12/THIRD-PARTY-NOTICES.TXT)
- Lizenztext: [SPDX-MIT.txt](licenses/third-party/nuget/Microsoft.Extensions.Diagnostics/10.0.12/SPDX-MIT.txt)
- Lizenztext: [PACKAGE-NOTICE.txt](licenses/third-party/nuget/Microsoft.Extensions.Diagnostics/10.0.12/PACKAGE-NOTICE.txt)

### Microsoft.Extensions.Diagnostics.Abstractions 10.0.12

- Lizenz: MIT
- Copyright laut Paket: © Microsoft Corporation. All rights reserved.
- Autoren laut Paket: Microsoft
- Upstream: https://github.com/dotnet/dotnet
- Lizenztext: [THIRD-PARTY-NOTICES.TXT](licenses/third-party/nuget/Microsoft.Extensions.Diagnostics.Abstractions/10.0.12/THIRD-PARTY-NOTICES.TXT)
- Lizenztext: [SPDX-MIT.txt](licenses/third-party/nuget/Microsoft.Extensions.Diagnostics.Abstractions/10.0.12/SPDX-MIT.txt)
- Lizenztext: [PACKAGE-NOTICE.txt](licenses/third-party/nuget/Microsoft.Extensions.Diagnostics.Abstractions/10.0.12/PACKAGE-NOTICE.txt)

### Microsoft.Extensions.Diagnostics.ExceptionSummarization 10.10.0

- Lizenz: MIT
- Copyright laut Paket: © Microsoft Corporation. All rights reserved.
- Autoren laut Paket: Microsoft
- Upstream: https://github.com/dotnet/extensions
- Lizenztext: [SPDX-MIT.txt](licenses/third-party/nuget/Microsoft.Extensions.Diagnostics.ExceptionSummarization/10.10.0/SPDX-MIT.txt)
- Lizenztext: [PACKAGE-NOTICE.txt](licenses/third-party/nuget/Microsoft.Extensions.Diagnostics.ExceptionSummarization/10.10.0/PACKAGE-NOTICE.txt)

### Microsoft.Extensions.FileProviders.Abstractions 10.0.12

- Lizenz: MIT
- Copyright laut Paket: © Microsoft Corporation. All rights reserved.
- Autoren laut Paket: Microsoft
- Upstream: https://github.com/dotnet/dotnet
- Lizenztext: [THIRD-PARTY-NOTICES.TXT](licenses/third-party/nuget/Microsoft.Extensions.FileProviders.Abstractions/10.0.12/THIRD-PARTY-NOTICES.TXT)
- Lizenztext: [SPDX-MIT.txt](licenses/third-party/nuget/Microsoft.Extensions.FileProviders.Abstractions/10.0.12/SPDX-MIT.txt)
- Lizenztext: [PACKAGE-NOTICE.txt](licenses/third-party/nuget/Microsoft.Extensions.FileProviders.Abstractions/10.0.12/PACKAGE-NOTICE.txt)

### Microsoft.Extensions.Hosting.Abstractions 10.0.12

- Lizenz: MIT
- Copyright laut Paket: © Microsoft Corporation. All rights reserved.
- Autoren laut Paket: Microsoft
- Upstream: https://github.com/dotnet/dotnet
- Lizenztext: [THIRD-PARTY-NOTICES.TXT](licenses/third-party/nuget/Microsoft.Extensions.Hosting.Abstractions/10.0.12/THIRD-PARTY-NOTICES.TXT)
- Lizenztext: [SPDX-MIT.txt](licenses/third-party/nuget/Microsoft.Extensions.Hosting.Abstractions/10.0.12/SPDX-MIT.txt)
- Lizenztext: [PACKAGE-NOTICE.txt](licenses/third-party/nuget/Microsoft.Extensions.Hosting.Abstractions/10.0.12/PACKAGE-NOTICE.txt)

### Microsoft.Extensions.Http 10.0.12

- Lizenz: MIT
- Copyright laut Paket: © Microsoft Corporation. All rights reserved.
- Autoren laut Paket: Microsoft
- Upstream: https://github.com/dotnet/dotnet
- Lizenztext: [THIRD-PARTY-NOTICES.TXT](licenses/third-party/nuget/Microsoft.Extensions.Http/10.0.12/THIRD-PARTY-NOTICES.TXT)
- Lizenztext: [SPDX-MIT.txt](licenses/third-party/nuget/Microsoft.Extensions.Http/10.0.12/SPDX-MIT.txt)
- Lizenztext: [PACKAGE-NOTICE.txt](licenses/third-party/nuget/Microsoft.Extensions.Http/10.0.12/PACKAGE-NOTICE.txt)

### Microsoft.Extensions.Http.Diagnostics 10.10.0

- Lizenz: MIT
- Copyright laut Paket: © Microsoft Corporation. All rights reserved.
- Autoren laut Paket: Microsoft
- Upstream: https://github.com/dotnet/extensions
- Lizenztext: [SPDX-MIT.txt](licenses/third-party/nuget/Microsoft.Extensions.Http.Diagnostics/10.10.0/SPDX-MIT.txt)
- Lizenztext: [PACKAGE-NOTICE.txt](licenses/third-party/nuget/Microsoft.Extensions.Http.Diagnostics/10.10.0/PACKAGE-NOTICE.txt)

### Microsoft.Extensions.Http.Resilience 10.10.0

- Lizenz: MIT
- Copyright laut Paket: © Microsoft Corporation. All rights reserved.
- Autoren laut Paket: Microsoft
- Upstream: https://github.com/dotnet/extensions
- Lizenztext: [SPDX-MIT.txt](licenses/third-party/nuget/Microsoft.Extensions.Http.Resilience/10.10.0/SPDX-MIT.txt)
- Lizenztext: [PACKAGE-NOTICE.txt](licenses/third-party/nuget/Microsoft.Extensions.Http.Resilience/10.10.0/PACKAGE-NOTICE.txt)

### Microsoft.Extensions.Logging 10.0.12

- Lizenz: MIT
- Copyright laut Paket: © Microsoft Corporation. All rights reserved.
- Autoren laut Paket: Microsoft
- Upstream: https://github.com/dotnet/dotnet
- Lizenztext: [THIRD-PARTY-NOTICES.TXT](licenses/third-party/nuget/Microsoft.Extensions.Logging/10.0.12/THIRD-PARTY-NOTICES.TXT)
- Lizenztext: [SPDX-MIT.txt](licenses/third-party/nuget/Microsoft.Extensions.Logging/10.0.12/SPDX-MIT.txt)
- Lizenztext: [PACKAGE-NOTICE.txt](licenses/third-party/nuget/Microsoft.Extensions.Logging/10.0.12/PACKAGE-NOTICE.txt)

### Microsoft.Extensions.Logging.Abstractions 10.0.12

- Lizenz: MIT
- Copyright laut Paket: © Microsoft Corporation. All rights reserved.
- Autoren laut Paket: Microsoft
- Upstream: https://github.com/dotnet/dotnet
- Lizenztext: [THIRD-PARTY-NOTICES.TXT](licenses/third-party/nuget/Microsoft.Extensions.Logging.Abstractions/10.0.12/THIRD-PARTY-NOTICES.TXT)
- Lizenztext: [SPDX-MIT.txt](licenses/third-party/nuget/Microsoft.Extensions.Logging.Abstractions/10.0.12/SPDX-MIT.txt)
- Lizenztext: [PACKAGE-NOTICE.txt](licenses/third-party/nuget/Microsoft.Extensions.Logging.Abstractions/10.0.12/PACKAGE-NOTICE.txt)

### Microsoft.Extensions.Logging.Configuration 10.0.12

- Lizenz: MIT
- Copyright laut Paket: © Microsoft Corporation. All rights reserved.
- Autoren laut Paket: Microsoft
- Upstream: https://github.com/dotnet/dotnet
- Lizenztext: [THIRD-PARTY-NOTICES.TXT](licenses/third-party/nuget/Microsoft.Extensions.Logging.Configuration/10.0.12/THIRD-PARTY-NOTICES.TXT)
- Lizenztext: [SPDX-MIT.txt](licenses/third-party/nuget/Microsoft.Extensions.Logging.Configuration/10.0.12/SPDX-MIT.txt)
- Lizenztext: [PACKAGE-NOTICE.txt](licenses/third-party/nuget/Microsoft.Extensions.Logging.Configuration/10.0.12/PACKAGE-NOTICE.txt)

### Microsoft.Extensions.ObjectPool 10.0.12

- Lizenz: MIT
- Copyright laut Paket: © Microsoft Corporation. All rights reserved.
- Autoren laut Paket: Microsoft
- Upstream: https://github.com/dotnet/dotnet
- Lizenztext: [THIRD-PARTY-NOTICES.TXT](licenses/third-party/nuget/Microsoft.Extensions.ObjectPool/10.0.12/THIRD-PARTY-NOTICES.TXT)
- Lizenztext: [SPDX-MIT.txt](licenses/third-party/nuget/Microsoft.Extensions.ObjectPool/10.0.12/SPDX-MIT.txt)
- Lizenztext: [PACKAGE-NOTICE.txt](licenses/third-party/nuget/Microsoft.Extensions.ObjectPool/10.0.12/PACKAGE-NOTICE.txt)

### Microsoft.Extensions.Options 10.0.12

- Lizenz: MIT
- Copyright laut Paket: © Microsoft Corporation. All rights reserved.
- Autoren laut Paket: Microsoft
- Upstream: https://github.com/dotnet/dotnet
- Lizenztext: [THIRD-PARTY-NOTICES.TXT](licenses/third-party/nuget/Microsoft.Extensions.Options/10.0.12/THIRD-PARTY-NOTICES.TXT)
- Lizenztext: [SPDX-MIT.txt](licenses/third-party/nuget/Microsoft.Extensions.Options/10.0.12/SPDX-MIT.txt)
- Lizenztext: [PACKAGE-NOTICE.txt](licenses/third-party/nuget/Microsoft.Extensions.Options/10.0.12/PACKAGE-NOTICE.txt)

### Microsoft.Extensions.Options.ConfigurationExtensions 10.0.12

- Lizenz: MIT
- Copyright laut Paket: © Microsoft Corporation. All rights reserved.
- Autoren laut Paket: Microsoft
- Upstream: https://github.com/dotnet/dotnet
- Lizenztext: [THIRD-PARTY-NOTICES.TXT](licenses/third-party/nuget/Microsoft.Extensions.Options.ConfigurationExtensions/10.0.12/THIRD-PARTY-NOTICES.TXT)
- Lizenztext: [SPDX-MIT.txt](licenses/third-party/nuget/Microsoft.Extensions.Options.ConfigurationExtensions/10.0.12/SPDX-MIT.txt)
- Lizenztext: [PACKAGE-NOTICE.txt](licenses/third-party/nuget/Microsoft.Extensions.Options.ConfigurationExtensions/10.0.12/PACKAGE-NOTICE.txt)

### Microsoft.Extensions.Primitives 10.0.12

- Lizenz: MIT
- Copyright laut Paket: © Microsoft Corporation. All rights reserved.
- Autoren laut Paket: Microsoft
- Upstream: https://github.com/dotnet/dotnet
- Lizenztext: [THIRD-PARTY-NOTICES.TXT](licenses/third-party/nuget/Microsoft.Extensions.Primitives/10.0.12/THIRD-PARTY-NOTICES.TXT)
- Lizenztext: [SPDX-MIT.txt](licenses/third-party/nuget/Microsoft.Extensions.Primitives/10.0.12/SPDX-MIT.txt)
- Lizenztext: [PACKAGE-NOTICE.txt](licenses/third-party/nuget/Microsoft.Extensions.Primitives/10.0.12/PACKAGE-NOTICE.txt)

### Microsoft.Extensions.Resilience 10.10.0

- Lizenz: MIT
- Copyright laut Paket: © Microsoft Corporation. All rights reserved.
- Autoren laut Paket: Microsoft
- Upstream: https://github.com/dotnet/extensions
- Lizenztext: [SPDX-MIT.txt](licenses/third-party/nuget/Microsoft.Extensions.Resilience/10.10.0/SPDX-MIT.txt)
- Lizenztext: [PACKAGE-NOTICE.txt](licenses/third-party/nuget/Microsoft.Extensions.Resilience/10.10.0/PACKAGE-NOTICE.txt)

### Microsoft.Extensions.Telemetry 10.10.0

- Lizenz: MIT
- Copyright laut Paket: © Microsoft Corporation. All rights reserved.
- Autoren laut Paket: Microsoft
- Upstream: https://github.com/dotnet/extensions
- Lizenztext: [SPDX-MIT.txt](licenses/third-party/nuget/Microsoft.Extensions.Telemetry/10.10.0/SPDX-MIT.txt)
- Lizenztext: [PACKAGE-NOTICE.txt](licenses/third-party/nuget/Microsoft.Extensions.Telemetry/10.10.0/PACKAGE-NOTICE.txt)

### Microsoft.Extensions.Telemetry.Abstractions 10.10.0

- Lizenz: MIT
- Copyright laut Paket: © Microsoft Corporation. All rights reserved.
- Autoren laut Paket: Microsoft
- Upstream: https://github.com/dotnet/extensions
- Lizenztext: [SPDX-MIT.txt](licenses/third-party/nuget/Microsoft.Extensions.Telemetry.Abstractions/10.10.0/SPDX-MIT.txt)
- Lizenztext: [PACKAGE-NOTICE.txt](licenses/third-party/nuget/Microsoft.Extensions.Telemetry.Abstractions/10.10.0/PACKAGE-NOTICE.txt)

### Microsoft.Identity.Client 4.92.0

- Lizenz: MIT
- Copyright laut Paket: © Microsoft Corporation. All rights reserved.
- Autoren laut Paket: Microsoft
- Upstream: https://github.com/AzureAD/microsoft-authentication-library-for-dotnet
- Lizenztext: [SPDX-MIT.txt](licenses/third-party/nuget/Microsoft.Identity.Client/4.92.0/SPDX-MIT.txt)
- Lizenztext: [PACKAGE-NOTICE.txt](licenses/third-party/nuget/Microsoft.Identity.Client/4.92.0/PACKAGE-NOTICE.txt)

### Microsoft.IdentityModel.Abstractions 8.16.0

- Lizenz: MIT
- Copyright laut Paket: © Microsoft Corporation. All rights reserved.
- Autoren laut Paket: Microsoft
- Upstream: https://github.com/AzureAD/azure-activedirectory-identitymodel-extensions-for-dotnet
- Lizenztext: [SPDX-MIT.txt](licenses/third-party/nuget/Microsoft.IdentityModel.Abstractions/8.16.0/SPDX-MIT.txt)
- Lizenztext: [PACKAGE-NOTICE.txt](licenses/third-party/nuget/Microsoft.IdentityModel.Abstractions/8.16.0/PACKAGE-NOTICE.txt)

### Microsoft.IdentityModel.JsonWebTokens 8.16.0

- Lizenz: MIT
- Copyright laut Paket: © Microsoft Corporation. All rights reserved.
- Autoren laut Paket: Microsoft
- Upstream: https://github.com/AzureAD/azure-activedirectory-identitymodel-extensions-for-dotnet
- Lizenztext: [SPDX-MIT.txt](licenses/third-party/nuget/Microsoft.IdentityModel.JsonWebTokens/8.16.0/SPDX-MIT.txt)
- Lizenztext: [PACKAGE-NOTICE.txt](licenses/third-party/nuget/Microsoft.IdentityModel.JsonWebTokens/8.16.0/PACKAGE-NOTICE.txt)

### Microsoft.IdentityModel.Logging 8.16.0

- Lizenz: MIT
- Copyright laut Paket: © Microsoft Corporation. All rights reserved.
- Autoren laut Paket: Microsoft
- Upstream: https://github.com/AzureAD/azure-activedirectory-identitymodel-extensions-for-dotnet
- Lizenztext: [SPDX-MIT.txt](licenses/third-party/nuget/Microsoft.IdentityModel.Logging/8.16.0/SPDX-MIT.txt)
- Lizenztext: [PACKAGE-NOTICE.txt](licenses/third-party/nuget/Microsoft.IdentityModel.Logging/8.16.0/PACKAGE-NOTICE.txt)

### Microsoft.IdentityModel.Protocols 8.16.0

- Lizenz: MIT
- Copyright laut Paket: © Microsoft Corporation. All rights reserved.
- Autoren laut Paket: Microsoft
- Upstream: https://github.com/AzureAD/azure-activedirectory-identitymodel-extensions-for-dotnet
- Lizenztext: [SPDX-MIT.txt](licenses/third-party/nuget/Microsoft.IdentityModel.Protocols/8.16.0/SPDX-MIT.txt)
- Lizenztext: [PACKAGE-NOTICE.txt](licenses/third-party/nuget/Microsoft.IdentityModel.Protocols/8.16.0/PACKAGE-NOTICE.txt)

### Microsoft.IdentityModel.Protocols.OpenIdConnect 8.16.0

- Lizenz: MIT
- Copyright laut Paket: © Microsoft Corporation. All rights reserved.
- Autoren laut Paket: Microsoft
- Upstream: https://github.com/AzureAD/azure-activedirectory-identitymodel-extensions-for-dotnet
- Lizenztext: [SPDX-MIT.txt](licenses/third-party/nuget/Microsoft.IdentityModel.Protocols.OpenIdConnect/8.16.0/SPDX-MIT.txt)
- Lizenztext: [PACKAGE-NOTICE.txt](licenses/third-party/nuget/Microsoft.IdentityModel.Protocols.OpenIdConnect/8.16.0/PACKAGE-NOTICE.txt)

### Microsoft.IdentityModel.Tokens 8.16.0

- Lizenz: MIT
- Copyright laut Paket: © Microsoft Corporation. All rights reserved.
- Autoren laut Paket: Microsoft
- Upstream: https://github.com/AzureAD/azure-activedirectory-identitymodel-extensions-for-dotnet
- Lizenztext: [SPDX-MIT.txt](licenses/third-party/nuget/Microsoft.IdentityModel.Tokens/8.16.0/SPDX-MIT.txt)
- Lizenztext: [PACKAGE-NOTICE.txt](licenses/third-party/nuget/Microsoft.IdentityModel.Tokens/8.16.0/PACKAGE-NOTICE.txt)

### Microsoft.SqlServer.Server 1.0.0

- Lizenz: MIT
- Copyright laut Paket: © Microsoft Corporation. All rights reserved.
- Autoren laut Paket: Microsoft
- Upstream: https://github.com/dotnet/sqlclient
- Lizenztext: [SPDX-MIT.txt](licenses/third-party/nuget/Microsoft.SqlServer.Server/1.0.0/SPDX-MIT.txt)
- Lizenztext: [PACKAGE-NOTICE.txt](licenses/third-party/nuget/Microsoft.SqlServer.Server/1.0.0/PACKAGE-NOTICE.txt)

### MySqlConnector 2.6.2

- Lizenz: MIT
- Copyright laut Paket: Copyright 2016–2026 Bradley Grainger
- Autoren laut Paket: Bradley Grainger
- Upstream: https://github.com/mysql-net/MySqlConnector.git
- Lizenztext: [SPDX-MIT.txt](licenses/third-party/nuget/MySqlConnector/2.6.2/SPDX-MIT.txt)
- Lizenztext: [PACKAGE-NOTICE.txt](licenses/third-party/nuget/MySqlConnector/2.6.2/PACKAGE-NOTICE.txt)

### Npgsql 10.0.3

- Lizenz: PostgreSQL
- Copyright laut Paket: Copyright 2025 © The Npgsql Development Team
- Autoren laut Paket: Shay Rojansky,Nikita Kazmin,Brar Piening,Nino Floris,Yoh Deadfall,Austin Drenski,Emil Lenngren,Francisco Figueiredo Jr.,Kenji Uno
- Upstream: https://github.com/npgsql/npgsql
- Lizenztext: [SPDX-PostgreSQL.txt](licenses/third-party/nuget/Npgsql/10.0.3/SPDX-PostgreSQL.txt)
- Lizenztext: [PACKAGE-NOTICE.txt](licenses/third-party/nuget/Npgsql/10.0.3/PACKAGE-NOTICE.txt)

### OPCFoundation.NetStandard.Opc.Ua.Client 2.0.1

- Lizenz: MIT
- Copyright laut Paket: Copyright © 2004-2025 OPC Foundation, Inc
- Autoren laut Paket: OPC Foundation
- Upstream: https://github.com/OPCFoundation/UA-.NETStandard
- Lizenztext: [LICENSE.txt](licenses/third-party/nuget/OPCFoundation.NetStandard.Opc.Ua.Client/2.0.1/LICENSE.txt)
- Lizenztext: [PACKAGE-NOTICE.txt](licenses/third-party/nuget/OPCFoundation.NetStandard.Opc.Ua.Client/2.0.1/PACKAGE-NOTICE.txt)

### OPCFoundation.NetStandard.Opc.Ua.Configuration 2.0.1

- Lizenz: MIT
- Copyright laut Paket: Copyright © 2004-2025 OPC Foundation, Inc
- Autoren laut Paket: OPC Foundation
- Upstream: https://github.com/OPCFoundation/UA-.NETStandard
- Lizenztext: [LICENSE.txt](licenses/third-party/nuget/OPCFoundation.NetStandard.Opc.Ua.Configuration/2.0.1/LICENSE.txt)
- Lizenztext: [PACKAGE-NOTICE.txt](licenses/third-party/nuget/OPCFoundation.NetStandard.Opc.Ua.Configuration/2.0.1/PACKAGE-NOTICE.txt)

### OPCFoundation.NetStandard.Opc.Ua.Core 2.0.1

- Lizenz: MIT
- Copyright laut Paket: Copyright © 2004-2025 OPC Foundation, Inc
- Autoren laut Paket: OPC Foundation
- Upstream: https://github.com/OPCFoundation/UA-.NETStandard
- Lizenztext: [LICENSE.txt](licenses/third-party/nuget/OPCFoundation.NetStandard.Opc.Ua.Core/2.0.1/LICENSE.txt)
- Lizenztext: [PACKAGE-NOTICE.txt](licenses/third-party/nuget/OPCFoundation.NetStandard.Opc.Ua.Core/2.0.1/PACKAGE-NOTICE.txt)

### OPCFoundation.NetStandard.Opc.Ua.Core.Schema 2.0.1

- Lizenz: MIT
- Copyright laut Paket: Copyright © 2004-2025 OPC Foundation, Inc
- Autoren laut Paket: OPC Foundation
- Upstream: https://github.com/OPCFoundation/UA-.NETStandard
- Lizenztext: [LICENSE.txt](licenses/third-party/nuget/OPCFoundation.NetStandard.Opc.Ua.Core.Schema/2.0.1/LICENSE.txt)
- Lizenztext: [PACKAGE-NOTICE.txt](licenses/third-party/nuget/OPCFoundation.NetStandard.Opc.Ua.Core.Schema/2.0.1/PACKAGE-NOTICE.txt)

### OPCFoundation.NetStandard.Opc.Ua.Core.Types 2.0.1

- Lizenz: MIT
- Copyright laut Paket: Copyright © 2004-2025 OPC Foundation, Inc
- Autoren laut Paket: OPC Foundation
- Upstream: https://github.com/OPCFoundation/UA-.NETStandard
- Lizenztext: [LICENSE.txt](licenses/third-party/nuget/OPCFoundation.NetStandard.Opc.Ua.Core.Types/2.0.1/LICENSE.txt)
- Lizenztext: [PACKAGE-NOTICE.txt](licenses/third-party/nuget/OPCFoundation.NetStandard.Opc.Ua.Core.Types/2.0.1/PACKAGE-NOTICE.txt)

### OPCFoundation.NetStandard.Opc.Ua.Security.Certificates 2.0.1

- Lizenz: MIT
- Copyright laut Paket: Copyright © 2004-2025 OPC Foundation, Inc
- Autoren laut Paket: OPC Foundation
- Upstream: https://github.com/OPCFoundation/UA-.NETStandard
- Lizenztext: [LICENSE.txt](licenses/third-party/nuget/OPCFoundation.NetStandard.Opc.Ua.Security.Certificates/2.0.1/LICENSE.txt)
- Lizenztext: [PACKAGE-NOTICE.txt](licenses/third-party/nuget/OPCFoundation.NetStandard.Opc.Ua.Security.Certificates/2.0.1/PACKAGE-NOTICE.txt)

### OPCFoundation.NetStandard.Opc.Ua.Types 2.0.1

- Lizenz: MIT
- Copyright laut Paket: Copyright © 2004-2025 OPC Foundation, Inc
- Autoren laut Paket: OPC Foundation
- Upstream: https://github.com/OPCFoundation/UA-.NETStandard
- Lizenztext: [LICENSE.txt](licenses/third-party/nuget/OPCFoundation.NetStandard.Opc.Ua.Types/2.0.1/LICENSE.txt)
- Lizenztext: [PACKAGE-NOTICE.txt](licenses/third-party/nuget/OPCFoundation.NetStandard.Opc.Ua.Types/2.0.1/PACKAGE-NOTICE.txt)

### Polly.Core 8.4.2

- Lizenz: BSD-3-Clause
- Copyright laut Paket: Copyright (c) 2024, App vNext
- Autoren laut Paket: Michael Wolfenden, App vNext
- Upstream: https://github.com/App-vNext/Polly
- Lizenztext: [SPDX-BSD-3-Clause.txt](licenses/third-party/nuget/Polly.Core/8.4.2/SPDX-BSD-3-Clause.txt)
- Lizenztext: [LICENSE](licenses/third-party/upstream/polly-8.4.2/LICENSE)
- Lizenztext: [PACKAGE-NOTICE.txt](licenses/third-party/nuget/Polly.Core/8.4.2/PACKAGE-NOTICE.txt)

### Polly.Extensions 8.4.2

- Lizenz: BSD-3-Clause
- Copyright laut Paket: Copyright (c) 2024, App vNext
- Autoren laut Paket: Michael Wolfenden, App vNext
- Upstream: https://github.com/App-vNext/Polly
- Lizenztext: [SPDX-BSD-3-Clause.txt](licenses/third-party/nuget/Polly.Extensions/8.4.2/SPDX-BSD-3-Clause.txt)
- Lizenztext: [LICENSE](licenses/third-party/upstream/polly-8.4.2/LICENSE)
- Lizenztext: [PACKAGE-NOTICE.txt](licenses/third-party/nuget/Polly.Extensions/8.4.2/PACKAGE-NOTICE.txt)

### Polly.RateLimiting 8.4.2

- Lizenz: BSD-3-Clause
- Copyright laut Paket: Copyright (c) 2024, App vNext
- Autoren laut Paket: Michael Wolfenden, App vNext
- Upstream: https://github.com/App-vNext/Polly
- Lizenztext: [SPDX-BSD-3-Clause.txt](licenses/third-party/nuget/Polly.RateLimiting/8.4.2/SPDX-BSD-3-Clause.txt)
- Lizenztext: [LICENSE](licenses/third-party/upstream/polly-8.4.2/LICENSE)
- Lizenztext: [PACKAGE-NOTICE.txt](licenses/third-party/nuget/Polly.RateLimiting/8.4.2/PACKAGE-NOTICE.txt)

### runtimepack.Microsoft.NETCore.App.Runtime.win-x64 10.0.14

- Lizenz: MIT plus Microsoft .NET Library / Windows SDK terms; see per-file attribution
- Copyright laut Paket: © Microsoft Corporation. All rights reserved.
- Autoren laut Paket: Microsoft
- Upstream: https://github.com/dotnet/dotnet
- Lizenztext: [LICENSE.TXT](licenses/third-party/nuget/Microsoft.NETCore.App.Runtime.win-x64/10.0.14/LICENSE.TXT)
- Lizenztext: [THIRD-PARTY-NOTICES.TXT](licenses/third-party/nuget/Microsoft.NETCore.App.Runtime.win-x64/10.0.14/THIRD-PARTY-NOTICES.TXT)
- Lizenztext: [SPDX-MIT.txt](licenses/third-party/nuget/Microsoft.NETCore.App.Runtime.win-x64/10.0.14/SPDX-MIT.txt)
- Lizenztext: [PACKAGE-NOTICE.txt](licenses/third-party/nuget/Microsoft.NETCore.App.Runtime.win-x64/10.0.14/PACKAGE-NOTICE.txt)

### runtimepack.Microsoft.WindowsDesktop.App.Runtime.win-x64 10.0.14

- Lizenz: MIT plus Microsoft .NET Library / Windows SDK terms; see per-file attribution
- Copyright laut Paket: © Microsoft Corporation. All rights reserved.
- Autoren laut Paket: Microsoft
- Upstream: https://github.com/dotnet/dotnet
- Lizenztext: [LICENSE](licenses/third-party/nuget/Microsoft.WindowsDesktop.App.Runtime.win-x64/10.0.14/LICENSE)
- Lizenztext: [SPDX-MIT.txt](licenses/third-party/nuget/Microsoft.WindowsDesktop.App.Runtime.win-x64/10.0.14/SPDX-MIT.txt)
- Lizenztext: [PACKAGE-NOTICE.txt](licenses/third-party/nuget/Microsoft.WindowsDesktop.App.Runtime.win-x64/10.0.14/PACKAGE-NOTICE.txt)

### SQLitePCLRaw.bundle_e_sqlite3 2.1.13

- Lizenz: Apache-2.0
- Copyright laut Paket: Copyright 2014-2024 SourceGear, LLC
- Autoren laut Paket: Eric Sink
- Upstream: https://github.com/ericsink/SQLitePCL.raw
- Lizenztext: [SPDX-Apache-2.0.txt](licenses/third-party/nuget/SQLitePCLRaw.bundle_e_sqlite3/2.1.13/SPDX-Apache-2.0.txt)
- Lizenztext: [PACKAGE-NOTICE.txt](licenses/third-party/nuget/SQLitePCLRaw.bundle_e_sqlite3/2.1.13/PACKAGE-NOTICE.txt)

### SQLitePCLRaw.core 2.1.13

- Lizenz: Apache-2.0
- Copyright laut Paket: Copyright 2014-2024 SourceGear, LLC
- Autoren laut Paket: Eric Sink
- Upstream: https://github.com/ericsink/SQLitePCL.raw
- Lizenztext: [SPDX-Apache-2.0.txt](licenses/third-party/nuget/SQLitePCLRaw.core/2.1.13/SPDX-Apache-2.0.txt)
- Lizenztext: [PACKAGE-NOTICE.txt](licenses/third-party/nuget/SQLitePCLRaw.core/2.1.13/PACKAGE-NOTICE.txt)

### SQLitePCLRaw.lib.e_sqlite3 2.1.13

- Lizenz: Apache-2.0
- Copyright laut Paket: Copyright 2014-2024 SourceGear, LLC
- Autoren laut Paket: Eric Sink
- Upstream: https://github.com/ericsink/SQLitePCL.raw
- Lizenztext: [SPDX-Apache-2.0.txt](licenses/third-party/nuget/SQLitePCLRaw.lib.e_sqlite3/2.1.13/SPDX-Apache-2.0.txt)
- Lizenztext: [PACKAGE-NOTICE.txt](licenses/third-party/nuget/SQLitePCLRaw.lib.e_sqlite3/2.1.13/PACKAGE-NOTICE.txt)

### SQLitePCLRaw.provider.e_sqlite3 2.1.13

- Lizenz: Apache-2.0
- Copyright laut Paket: Copyright 2014-2024 SourceGear, LLC
- Autoren laut Paket: Eric Sink
- Upstream: https://github.com/ericsink/SQLitePCL.raw
- Lizenztext: [SPDX-Apache-2.0.txt](licenses/third-party/nuget/SQLitePCLRaw.provider.e_sqlite3/2.1.13/SPDX-Apache-2.0.txt)
- Lizenztext: [PACKAGE-NOTICE.txt](licenses/third-party/nuget/SQLitePCLRaw.provider.e_sqlite3/2.1.13/PACKAGE-NOTICE.txt)

### SSH.NET 2026.0.0

- Lizenz: MIT
- Copyright laut Paket: Copyright © Renci 2010-2026
- Autoren laut Paket: Renci
- Upstream: https://github.com/sshnet/SSH.NET
- Lizenztext: [SPDX-MIT.txt](licenses/third-party/nuget/SSH.NET/2026.0.0/SPDX-MIT.txt)
- Lizenztext: [PACKAGE-NOTICE.txt](licenses/third-party/nuget/SSH.NET/2026.0.0/PACKAGE-NOTICE.txt)

### System.IdentityModel.Tokens.Jwt 8.16.0

- Lizenz: MIT
- Copyright laut Paket: © Microsoft Corporation. All rights reserved.
- Autoren laut Paket: Microsoft
- Upstream: https://github.com/AzureAD/azure-activedirectory-identitymodel-extensions-for-dotnet
- Lizenztext: [SPDX-MIT.txt](licenses/third-party/nuget/System.IdentityModel.Tokens.Jwt/8.16.0/SPDX-MIT.txt)
- Lizenztext: [PACKAGE-NOTICE.txt](licenses/third-party/nuget/System.IdentityModel.Tokens.Jwt/8.16.0/PACKAGE-NOTICE.txt)

### System.Threading.RateLimiting 10.0.12

- Lizenz: MIT
- Copyright laut Paket: © Microsoft Corporation. All rights reserved.
- Autoren laut Paket: Microsoft
- Upstream: https://github.com/dotnet/dotnet
- Lizenztext: [THIRD-PARTY-NOTICES.TXT](licenses/third-party/nuget/System.Threading.RateLimiting/10.0.12/THIRD-PARTY-NOTICES.TXT)
- Lizenztext: [SPDX-MIT.txt](licenses/third-party/nuget/System.Threading.RateLimiting/10.0.12/SPDX-MIT.txt)
- Lizenztext: [PACKAGE-NOTICE.txt](licenses/third-party/nuget/System.Threading.RateLimiting/10.0.12/PACKAGE-NOTICE.txt)

## Python, pip und native Komponenten

CPython 3.15.2: [Originaltext](licenses/third-party/python/LICENSE.txt). Die pip-Vendor-Lizenzen liegen vollständig unter `licenses/third-party/pip-26.3/`. Die zusätzlichen nativen Texte liegen unter `licenses/third-party/python-native/`. Native Microsoft-Laufzeiten behalten ihre eigenen Weitergabebedingungen.

libtommath.dll wird seit dem bereinigten Build nicht mehr mitgeliefert; das Originalarchiv bleibt als historische Nachweisquelle erhalten.

## GNU-/w64devkit-Werkzeuge

Die gesamte Toolchain wird weitergegeben, nicht nur GCC und GDB. Das Gesamtpaket hat unterschiedliche Lizenzen. Volltexte und Copyright-Hinweise wurden aus den passenden Source-Archiven übernommen: `licenses/third-party/w64devkit/`.

Die zum Binärpaket 2.11.0 passenden Archive, Anpassungen und Buildskripte befinden sich im MSIX unter `toolchains/w64devkit/source/source.tar`, `toolchains/w64devkit/src/` und `toolchains/w64devkit/Dockerfile`. Der Quellen-SHA256 ist `50ee43ca02b9ca49e0e16da7eaf9701c9a396a019ebb2416a93d16769d53e5ff`.

Bei jeder Weitergabe müssen diese Quellen und Hinweise erhalten bleiben. GNU-Bibliotheken mit LGPL können weitere Bedingungen für Modifikationen beziehungsweise Relinking haben; die Komponentenzuordnung ist im Prüfbericht erläutert.

## Extern installierte Treiber

NI-DAQmx/VISA, PEAK, Kvaser, Vector und benutzerdefinierte DLLs sind nicht Bestandteil des geprüften MSIX. Ihre Installation und Nutzung unterliegen den jeweiligen Hersteller-/Projektlizenzen.

## Entwicklungswerkzeug Doxygen 1.18.0

Doxygen wird ausschließlich zur Quellcode-Dokumentation verwendet, nicht im MSIX gebündelt. Werkzeuglizenz: GNU GPL Version 2. Der Hersteller nimmt die erzeugten Dokumente ausdrücklich von der Werkzeuglizenz aus; eigener Code bleibt MIT.

[Lizenztext](licenses/third-party/doxygen/1.18.0/LICENSE), [Herkunft und Verwendung](licenses/third-party/doxygen/1.18.0/NOTICE.md). Hinweise der erzeugten HTML-Assets bleiben erhalten.


## SVN-Integrationstestclient 1.15.0

Der Qualitätslauf verwendet einen per SHA-256 gepinnten Windows-Testclient. Er wird nicht mit dem MSIX oder als Werkzeug-Download weitergegeben. Die Originalhinweise für Subversion und sämtliche enthaltenen Bibliotheken stehen unter [Herkunft und Lizenzen](licenses/third-party/svn-tests/1.15.0/NOTICE.md).

## Optionale LabJack-/RedLab-Laufzeiten

Die neue DIO-/AIO-Anbindung verteilt keine Herstellerdateien. Lizenzvorprüfung und notwendige Hinweise: [LabJack und RedLab/MCC](docs/licensing/labjack-redlab.md), [Hinweis im Lizenzpaket](licenses/third-party/labjack-redlab/README.md). Versionen sind extern, nicht festgelegt und nicht mitgeliefert.
# Optionales lokales cab-PDF-Prüfwerkzeug

AP 8 ergänzt ausschließlich für den ausdrücklich aktivierten lokalen Handbuchtest
die in `build/requirements-cab-manual.txt` fest gebundenen Pakete pdfminer.six
20251230, charset-normalizer 3.5.2, cryptography 50.0.2, cffi 2.1.1 und pycparser
3.12. Die Originaltexte und ihr SHA-256-Inventar liegen unter
`licenses/optional-cab-manual/`. Sie werden nicht automatisch installiert und
sind keine Laufzeitabhängigkeit der Anwendung. Der Test prüft Pins und Lizenzdateien.
Hersteller-PDF und daraus extrahierte Beispiele bleiben lokale, ignorierte Daten.

## Barcodevorschau – ZXing.Net 0.16.11

Die cab-Grafikvorschau verwendet die unveränderte NuGet-Bibliothek ZXing.Net
0.16.11 von Michael Jahn und den ursprünglichen ZXing-Autoren unter Apache-2.0.
[Original-Lizenz](licenses/third-party/nuget/ZXing.Net/0.16.11/COPYING),
[Herkunftshinweis](licenses/third-party/nuget/ZXing.Net/0.16.11/PACKAGE-NOTICE.txt)
und [versionsbezogener Prüfvermerk](docs/licensing/cab-barcodes.md).
