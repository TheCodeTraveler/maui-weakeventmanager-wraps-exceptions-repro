using System.Reflection;
using Microsoft.Maui;
using Microsoft.Maui.Controls;
using Microsoft.Maui.Controls.Internals;
using Microsoft.Maui.Controls.Xaml.Diagnostics;
using Repro;

var leg = args.Length > 0 ? args[0] : string.Empty;

// Must be set before VisualDiagnostics reads it, or OnChildAdded returns early and raises nothing.
Environment.SetEnvironmentVariable("ENABLE_XAML_DIAGNOSTICS_SOURCE_INFO", "1");

var scenarios = leg switch
{
	"bug" => new[]
	{
		new Scenario("WeakEventManager.HandleEvent", Expect.Wrapped, RaiseWeakEventManager),
		new Scenario("Command.CanExecuteChanged", Expect.Wrapped, RaiseCommandCanExecuteChanged),
		new Scenario("VisualDiagnostics.VisualTreeChanged", Expect.Wrapped, RaiseVisualTreeChanged),
		new Scenario("BindingDiagnostics.BindingFailed", Expect.Wrapped, RaiseBindingFailed),
	},
	"control" => new[] { new Scenario("plain event", Expect.Raw, RaisePlainEvent) },
	// 10.0.101 is the last release where BindingFailed and VisualTreeChanged are plain events; WeakEventManager and Command already wrapped.
	"baseline" => new[]
	{
		new Scenario("VisualDiagnostics.VisualTreeChanged", Expect.Raw, RaiseVisualTreeChanged),
		new Scenario("BindingDiagnostics.BindingFailed", Expect.Raw, RaiseBindingFailed),
		new Scenario("WeakEventManager.HandleEvent", Expect.Wrapped, RaiseWeakEventManager),
		new Scenario("Command.CanExecuteChanged", Expect.Wrapped, RaiseCommandCanExecuteChanged),
	},
	"fix" => new[] { new Scenario("WeakEventManager copy with DoNotWrapExceptions", Expect.Raw, RaiseFixedWeakEventManager) },
	_ => null
};

if (scenarios is null)
{
	Console.Error.WriteLine("Usage: Repro bug|control|baseline|fix");
	return 2;
}

var mauiVersion = typeof(Command).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "unknown";
Console.WriteLine($"C31 runtime={Environment.Version} maui={mauiVersion} leg={leg}");

var allMatch = true;
var rows = new List<string>();
foreach (var scenario in scenarios)
{
	ThrowingSubscriber.HandlerCallCount = 0;
	Exception caught = null;
	try
	{
		scenario.Raise();
	}
	catch (Exception exception)
	{
		caught = exception;
	}

	var observed = Describe(caught);
	var expected = scenario.Expect == Expect.Wrapped
		? "TargetInvocationException (inner InvalidOperationException)"
		: "InvalidOperationException (no wrapper)";
	var matches = ThrowingSubscriber.HandlerCallCount == 1 && scenario.Expect switch
	{
		Expect.Wrapped => caught is TargetInvocationException { InnerException: InvalidOperationException { Message: ThrowingSubscriber.Message } },
		_ => caught is InvalidOperationException { Message: ThrowingSubscriber.Message }
	};
	allMatch &= matches;
	rows.Add($"| {scenario.Name} | {expected} | {observed} (handler calls: {ThrowingSubscriber.HandlerCallCount}) | {(matches ? "yes" : "NO")} |");
	Console.WriteLine($"C31 scenario={scenario.Name} observed={observed} handlerCalls={ThrowingSubscriber.HandlerCallCount} matches={matches}");
}

Directory.CreateDirectory("results");
File.WriteAllLines($"results/{leg}.md",
[
	$"### {leg} leg (MAUI {mauiVersion}, .NET {Environment.Version})",
	string.Empty,
	"| Scenario | Expected | Observed | Matches |",
	"|---|---|---|---|",
	.. rows
]);

Console.WriteLine($"C31 REPRO RESULT leg={leg} ok={allMatch} scenarios={scenarios.Length}");
return allMatch ? 0 : 1;

static string Describe(Exception exception) => exception switch
{
	null => "no exception",
	{ InnerException: not null } => $"{exception.GetType().Name} (inner {exception.InnerException.GetType().Name})",
	_ => exception.GetType().Name
};

static void RaiseWeakEventManager()
{
	var manager = new WeakEventManager();
	manager.AddEventHandler<EventArgs>(ThrowingSubscriber.OnEvent, "Raised");
	manager.HandleEvent(null, EventArgs.Empty, "Raised");
}

static void RaiseFixedWeakEventManager()
{
	var manager = new FixedWeakEventManager();
	manager.AddEventHandler((EventHandler<EventArgs>)ThrowingSubscriber.OnEvent, "Raised");
	manager.HandleEvent(null, EventArgs.Empty, "Raised");
}

static void RaiseCommandCanExecuteChanged()
{
	var command = new Command(() => { });
	command.CanExecuteChanged += ThrowingSubscriber.OnEvent;
	command.ChangeCanExecute();
}

static void RaiseVisualTreeChanged()
{
	VisualDiagnostics.VisualTreeChanged += ThrowingSubscriber.OnVisualTreeChanged;
	try
	{
		VisualDiagnostics.OnChildAdded(new Grid(), new Label(), 0);
	}
	finally
	{
		VisualDiagnostics.VisualTreeChanged -= ThrowingSubscriber.OnVisualTreeChanged;
	}
}

static void RaiseBindingFailed()
{
	// SendBindingFailure returns early unless this switch is on.
	AppContext.SetSwitch("Microsoft.Maui.RuntimeFeature.EnableMauiDiagnostics", true);
	BindingDiagnostics.BindingFailed += ThrowingSubscriber.OnBindingFailed;
	try
	{
		var label = new Label();
		label.SetBinding(Label.TextProperty, new Binding("DoesNotExist"));
		label.BindingContext = new object();
	}
	finally
	{
		BindingDiagnostics.BindingFailed -= ThrowingSubscriber.OnBindingFailed;
	}
}

static void RaisePlainEvent()
{
	EventHandler<EventArgs> plainEvent = null;
	plainEvent += ThrowingSubscriber.OnEvent;
	plainEvent(null, EventArgs.Empty);
}

enum Expect { Wrapped, Raw }

record Scenario(string Name, Expect Expect, Action Raise);

static class ThrowingSubscriber
{
	public const string Message = "thrown by the subscriber";

	public static int HandlerCallCount;

	public static void OnEvent(object sender, EventArgs args)
	{
		HandlerCallCount++;
		throw new InvalidOperationException(Message);
	}

	public static void OnVisualTreeChanged(object sender, VisualTreeChangeEventArgs args) => OnEvent(sender, args);

	public static void OnBindingFailed(object sender, BindingBaseErrorEventArgs args) => OnEvent(sender, args);
}
