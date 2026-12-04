# maui-weakeventmanager-wraps-exceptions-repro

`Microsoft.Maui.WeakEventManager.HandleEvent` calls each subscriber with `MethodInfo.Invoke`, so a subscriber's exception arrives as a `TargetInvocationException` ("Exception has been thrown by the target of an invocation"; in trimmed Release builds only the resource key `Arg_TargetInvocationException`). In .NET 11 this newly hits the public `VisualDiagnostics.VisualTreeChanged` (and `BindingDiagnostics.BindingFailed`), which delivered the subscriber's own exception in .NET 10.

CI: (run link added after the first run)
Upstream issue: (to be filed)

## Reproduce locally

Managed, no device or workload (needs the .NET 11.0.100 SDK):

```
dotnet run -c Release --project src/Repro -- bug       # exit 0: all three MAUI events wrap the exception
dotnet run -c Release --project src/Repro -- control   # exit 0: a plain C# event gives the raw exception
dotnet run -c Release --project src/Repro -- fix       # exit 0: DoNotWrapExceptions gives the raw exception
```

The .NET 10 baseline needs its own restore:

```
dotnet run -c Release --project src/Repro -p:ReproTfm=net10.0 -p:MauiVersion=10.0.90 -- baseline
```

## Observed vs expected

Every subscriber throws `InvalidOperationException("thrown by the subscriber")` and is called exactly once.

- Observed on MAUI 11.0.10: `WeakEventManager.HandleEvent`, `Command.CanExecuteChanged` and `VisualDiagnostics.VisualTreeChanged` throw `TargetInvocationException` with the `InvalidOperationException` as `InnerException`.
- Expected: the subscriber's own `InvalidOperationException`, as with a plain C# event or `VisualTreeChanged` on MAUI 10.0.90.
- Catch blocks on the original type, and logs and crash reports, only see the wrapper.

## Versions

- `Microsoft.Maui.Controls.Core` 11.0.10 on `net11.0`, SDK 11.0.100 (`global.json`)
- Baseline: 10.0.90 on `net10.0`
- Runners `ubuntu-24.04` and `windows-2025`
- `WeakEventManager.cs` is identical in 10.0.90, 11.0.10 and `main`.

## Legs

[`.github/workflows/repro.yml`](.github/workflows/repro.yml) is green only when the bug leg shows the bug AND the control, fix and baseline legs are clean. Each leg prints `C31 REPRO RESULT leg=<leg> ok=<bool>`, asserts that the subscriber ran exactly once, and writes an expected-vs-observed table (`results/<leg>.md`) to the job summary. A missing marker fails the leg.

| Leg | MAUI | Role | Proves |
|---|---|---|---|
| `bug` | 11.0.10 | bug | the three events wrap the subscriber's exception |
| `control` | 11.0.10 | control | the same subscriber on a plain `EventHandler` event gives the raw exception, so the wrapping comes from the invoke path |
| `fix` | 11.0.10 | fix | a copy of `WeakEventManager` that only adds `BindingFlags.DoNotWrapExceptions` gives the raw exception |
| `baseline` | 10.0.90 | regression | `VisualTreeChanged` gave the raw exception in .NET 10; `WeakEventManager` and `Command` already wrapped it |

The fix is a copy because user code can't patch `WeakEventManager`.

## Root cause and recommended fix

- `src/Core/src/WeakEventManager.cs`, `HandleEvent`: `handler.Invoke(subscriber, new[] { sender, args });` has no `BindingFlags.DoNotWrapExceptions` and no try/catch.
- The .NET 11 change comes from dotnet/maui#37645 and dotnet/maui#37382, which moved `BindingDiagnostics.BindingFailed` and `VisualDiagnostics.VisualTreeChanged` onto `WeakEventManager`.
- Fix: `handler.Invoke(subscriber, BindingFlags.DoNotWrapExceptions, null, new[] { sender, args }, null);`. `Core.csproj` also targets `netstandard2.0`, which lacks that flag, so guard it with `#if !NETSTANDARD2_0`. Code that catches `TargetInvocationException` today would change behavior, so .NET 12 is an option.
