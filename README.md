# maui-weakeventmanager-wraps-exceptions-repro

`Microsoft.Maui.WeakEventManager.HandleEvent` calls each subscriber with `MethodInfo.Invoke`, so a subscriber's exception arrives as a `TargetInvocationException` ("Exception has been thrown by the target of an invocation"; in Android and Apple Release builds only the resource key `Arg_TargetInvocationException`). This is a .NET 10 servicing regression, carried into 11.0. Up to MAUI 10.0.101, the public `BindingDiagnostics.BindingFailed` and `VisualDiagnostics.VisualTreeChanged` events delivered the subscriber's own exception. They have wrapped it since moving onto `WeakEventManager`: `BindingFailed` in 10.0.110 and `VisualTreeChanged` in 10.0.120, and both still do in 10.0.130 and 11.0.10.

CI: [run 47295169210](https://github.com/TheCodeTraveler/maui-weakeventmanager-wraps-exceptions-repro/actions/runs/47295169210)
Upstream issue: [dotnet/maui#41296](https://github.com/dotnet/maui/issues/41296)

## Reproduce locally

Managed, no device or workload (needs the .NET 11.0.100 SDK):

```
dotnet run -c Release --project src/Repro -- bug       # exit 0: all four MAUI events wrap the exception
dotnet run -c Release --project src/Repro -- control   # exit 0: a plain C# event gives the raw exception
dotnet run -c Release --project src/Repro -- fix       # exit 0: DoNotWrapExceptions gives the raw exception
```

The .NET 10 legs need their own restore and the .NET 10 runtime:

```
dotnet run -c Release --project src/Repro -p:ReproTfm=net10.0 -p:MauiVersion=10.0.130 -- bug       # exit 0: still wraps on the latest .NET 10 release
dotnet run -c Release --project src/Repro -p:ReproTfm=net10.0 -p:MauiVersion=10.0.101 -- baseline  # exit 0: BindingFailed and VisualTreeChanged are raw
```

## Observed vs expected

Every subscriber throws `InvalidOperationException("thrown by the subscriber")` and is called exactly once.

- Observed on MAUI 11.0.10 and 10.0.130: `WeakEventManager.HandleEvent`, `Command.CanExecuteChanged`, `VisualDiagnostics.VisualTreeChanged` and `BindingDiagnostics.BindingFailed` throw `TargetInvocationException` with the `InvalidOperationException` as `InnerException`.
- Expected: the subscriber's own `InvalidOperationException`, as with a plain C# event, or `BindingFailed` and `VisualTreeChanged` on MAUI 10.0.101.
- A `catch (InvalidOperationException)` misses it, and logs and crash reports lead with the generic wrapper and its message instead of the subscriber's error.

## Versions

- `Microsoft.Maui.Controls.Core` 11.0.10 on `net11.0`, SDK 11.0.100 (`global.json`)
- `Microsoft.Maui.Controls.Core` 10.0.130 (latest .NET 10 release, 2026-11-09) and 10.0.101 (last release with plain events) on `net10.0`
- Runners `ubuntu-24.04` and `windows-2025`

Bisected from the NuGet packages:

| MAUI | `BindingFailed` | `VisualTreeChanged` |
|---|---|---|
| 10.0.90, 10.0.100, 10.0.101 | raw | raw |
| 10.0.110 | wrapped | raw |
| 10.0.120, 10.0.130, 11.0.10 | wrapped | wrapped |

## Legs

[`.github/workflows/repro.yml`](.github/workflows/repro.yml) is green only when both bug legs show the bug AND the control, fix and baseline legs are clean. Each leg prints `C31 REPRO RESULT leg=<leg> ok=<bool>`, asserts that the subscriber ran exactly once, and writes an expected-vs-observed table (`results/<leg>.md`) to the job summary. A missing marker fails the leg.

| Leg | MAUI | Role | Proves |
|---|---|---|---|
| `bug` | 11.0.10 (`net11.0`) | bug | the four events wrap the subscriber's exception |
| `bug` | 10.0.130 (`net10.0`) | bug | the latest .NET 10 release wraps too |
| `control` | 11.0.10 | control | the same subscriber on a plain `EventHandler` event gives the raw exception, so the wrapping comes from the invoke path |
| `fix` | 11.0.10 | fix | a verbatim copy of `WeakEventManager` with only the invoke line changed gives the raw exception |
| `baseline` | 10.0.101 (`net10.0`) | regression | `BindingFailed` and `VisualTreeChanged` gave the raw exception; `WeakEventManager` and `Command` already wrapped |

The fix is a copy because user code can't patch `WeakEventManager`. [`FixedWeakEventManager.cs`](src/Repro/FixedWeakEventManager.cs) is `src/Core/src/WeakEventManager.cs` from [11.0.10](https://github.com/dotnet/maui/blob/5e4acac29f253a7e969c2bf0f6479eb110783be2/src/Core/src/WeakEventManager.cs). A diff against upstream shows only its four header comment lines, the namespace and type name, and line 98 (`handler.Invoke(subscriber, BindingFlags.DoNotWrapExceptions, null, new[] { sender, args }, null);`).

## Root cause and recommended fix

- `HandleEvent` has no `BindingFlags.DoNotWrapExceptions` and no try/catch. In [11.0.10, line 98](https://github.com/dotnet/maui/blob/5e4acac29f253a7e969c2bf0f6479eb110783be2/src/Core/src/WeakEventManager.cs#L98): `handler.Invoke(subscriber, new[] { sender, args });`.
- The file is identical (blob `e5af4e27`) in 10.0.x and 11.0.10. On `main` ([`41460628`](https://github.com/dotnet/maui/blob/41460628bae49807610b20ce11864fdab835417b/src/Core/src/WeakEventManager.cs#L110)), [dotnet/maui#40779](https://github.com/dotnet/maui/pull/40779) rewrote the loop, but [line 110](https://github.com/dotnet/maui/blob/41460628bae49807610b20ce11864fdab835417b/src/Core/src/WeakEventManager.cs#L110) is still `handler.Invoke(subscriber, parameters);` without the flag.
- The regression came from moving the two public events onto `WeakEventManager`: [dotnet/maui#37645](https://github.com/dotnet/maui/pull/37645) (`BindingFailed`, .NET 10 SR11, first in 10.0.110) and [dotnet/maui#37382](https://github.com/dotnet/maui/pull/37382) (`VisualTreeChanged`, SR12, first in 10.0.120). See [`BindingDiagnostics.cs` L16-L25](https://github.com/dotnet/maui/blob/5e4acac29f253a7e969c2bf0f6479eb110783be2/src/Controls/src/Core/Xaml/Diagnostics/BindingDiagnostics.cs#L16-L25) and [`VisualDiagnostics.cs` L110-L136](https://github.com/dotnet/maui/blob/5e4acac29f253a7e969c2bf0f6479eb110783be2/src/Core/src/VisualDiagnostics/VisualDiagnostics.cs#L110-L136) at 11.0.10.
- Fix: `handler.Invoke(subscriber, BindingFlags.DoNotWrapExceptions, null, new[] { sender, args }, null);`. `Core.csproj` also targets `netstandard2.0`, which lacks that flag, so guard it with `#if !NETSTANDARD2_0`.
- For `BindingFailed` and `VisualTreeChanged` the fix restores the 10.0.101 behavior. Code that catches `TargetInvocationException` from `Command` or `RequestedThemeChanged` today would change behavior, so for those long-standing users .NET 12 is an option.
