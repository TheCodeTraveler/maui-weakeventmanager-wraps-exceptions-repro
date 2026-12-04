// Copy of Microsoft.Maui.WeakEventManager (MIT, (c) .NET Foundation and Contributors)
// reduced to what the repro needs. The only change is BindingFlags.DoNotWrapExceptions in HandleEvent.
using System.Reflection;

namespace Repro;

public sealed class FixedWeakEventManager
{
	readonly Dictionary<string, List<(WeakReference Subscriber, MethodInfo Handler)>> eventHandlers = new(StringComparer.Ordinal);

	public void AddEventHandler(Delegate handler, string eventName)
	{
		if (!eventHandlers.TryGetValue(eventName, out var subscriptions))
		{
			subscriptions = new();
			eventHandlers.Add(eventName, subscriptions);
		}

		subscriptions.Add((new WeakReference(handler.Target), handler.Method));
	}

	public void HandleEvent(object sender, object args, string eventName)
	{
		if (!eventHandlers.TryGetValue(eventName, out var subscriptions))
			return;

		foreach (var (subscriber, handler) in subscriptions.ToArray())
		{
			// The fix: propagate the subscriber's own exception instead of a TargetInvocationException.
			handler.Invoke(subscriber.Target, BindingFlags.DoNotWrapExceptions, null, new[] { sender, args }, null);
		}
	}
}
