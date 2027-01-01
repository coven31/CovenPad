# Third-party components

CovenPad combines a self-contained .NET application for Windows with a browser client. See `packages.lock.json` next to each .NET project and [package-lock.json](src/CovenPad.Web/package-lock.json) for the resolved versions.

| Component | Purpose | License |
|---|---|---|
| [.NET](https://github.com/dotnet/runtime), [WPF](https://github.com/dotnet/wpf), [ASP.NET Core and SignalR](https://github.com/dotnet/aspnetcore) | Windows runtime, local server and real-time notifications | MIT, with separate runtime notices |
| [Windows SDK for .NET](https://www.nuget.org/packages/Microsoft.Windows.SDK.NET.Ref) | Windows APIs and projections | Microsoft package terms |
| [CommunityToolkit.Mvvm](https://github.com/CommunityToolkit/dotnet) | Commands and data binding | MIT |
| [QRCoder](https://github.com/codebude/QRCoder) | Pairing QR codes | MIT |
| [NAudio](https://github.com/naudio/NAudio) | Windows audio controls | MIT |
| [Microsoft.Data.Sqlite](https://github.com/dotnet/efcore) | Data access | MIT |
| [SQLitePCLRaw](https://github.com/ericsink/SQLitePCL.raw), [SQLite](https://sqlite.org/copyright.html) | Native database bindings and engine | Apache-2.0; SQLite is in the public domain |
| [React and React DOM](https://github.com/facebook/react), [React Router](https://github.com/remix-run/react-router), [Zustand](https://github.com/pmndrs/zustand) | Browser UI, navigation and state | MIT |
| [Lucide](https://lucide.dev/license) | UI icons, including work derived from Feather | ISC and MIT |
| [@noble/hashes](https://github.com/paulmillr/noble-hashes) | Incremental SHA-256 verification of uploads in a web worker | MIT |

Development and testing use [TypeScript](https://github.com/microsoft/TypeScript), [Node.js type definitions](https://github.com/DefinitelyTyped/DefinitelyTyped), [ESLint](https://eslint.org/), [Vite](https://vite.dev/), [Vitest](https://vitest.dev/), [Testing Library](https://testing-library.com/), [Playwright](https://playwright.dev/), [xUnit](https://xunit.net/) and [NSubstitute](https://nsubstitute.github.io/). These projects retain their respective licenses.

Windows packages include runtime and web notices in `notices/`. The installer is built with [Inno Setup](https://jrsoftware.org/isinfo.php), copyright Jordan Russell and Martijn Laan. Windows SDK components are subject to the [Windows SDK license](https://aka.ms/WinSDKLicenseURL). SQLitePCLRaw: copyright 2014–2024 SourceGear, LLC, under the [Apache License 2.0](https://www.apache.org/licenses/LICENSE-2.0).

## Additional MIT notices

- QRCoder: Copyright (c) 2013-2018 Raffael Herrmann.
- Microsoft.Data.Sqlite, ASP.NET Core SignalR and .NET libraries: Copyright (c) .NET Foundation and Contributors.
- tr46: Copyright (c) Sebastian Mayr.

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
