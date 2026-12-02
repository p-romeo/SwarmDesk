using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;

namespace SwarmDesk.E2ETests.Infrastructure;

public static class UiTree
{
    public static T? TryFindByName<T>(DependencyObject root, string name) where T : FrameworkElement
    {
        if (root is FrameworkElement feRoot)
        {
            if (string.Equals(feRoot.Name, name, StringComparison.Ordinal) && feRoot is T match)
                return match;

            if (feRoot.FindName(name) is T scoped)
                return scoped;
        }

        foreach (var child in EnumerateTree(root))
        {
            if (child is FrameworkElement fe && string.Equals(fe.Name, name, StringComparison.Ordinal) && fe is T match)
                return match;
        }

        return null;
    }

    public static T FindRequiredByName<T>(DependencyObject root, string name) where T : FrameworkElement
    {
        return TryFindByName<T>(root, name)
            ?? throw new Xunit.Sdk.XunitException($"Required UI element '{name}' of type {typeof(T).Name} was not found.");
    }

    public static List<T> FindAll<T>(DependencyObject root, Func<T, bool>? predicate = null) where T : DependencyObject
    {
        var list = new List<T>();
        foreach (var node in EnumerateTree(root))
        {
            if (node is T typed && (predicate is null || predicate(typed)))
                list.Add(typed);
        }
        return list;
    }

    public static Button? TryFindButtonByText(DependencyObject root, string textSubstring)
    {
        return FindAll<Button>(root).FirstOrDefault(b =>
        {
            string txt = ExtractText(b);
            return txt.Contains(textSubstring, StringComparison.OrdinalIgnoreCase);
        });
    }

    public static Button FindRequiredButtonByText(DependencyObject root, string textSubstring)
    {
        return TryFindButtonByText(root, textSubstring)
            ?? throw new Xunit.Sdk.XunitException($"Required Button containing text '{textSubstring}' was not found.");
    }

    public static string ExtractText(DependencyObject element)
    {
        if (element is ContentControl cc && cc.Content is string s)
            return s;

        var parts = new List<string>();
        foreach (var tb in FindAll<TextBlock>(element))
        {
            if (!string.IsNullOrWhiteSpace(tb.Text))
                parts.Add(tb.Text);
        }
        return string.Join(" ", parts);
    }

    public static void InvokeButton(Button button)
    {
        if (!button.IsEnabled)
            throw new Xunit.Sdk.XunitException($"Button '{button.Name}' ('{ExtractText(button)}') is disabled and cannot be invoked.");

        var peer = new ButtonAutomationPeer(button);
        if (peer.GetPattern(PatternInterface.Invoke) is IInvokeProvider invokeProvider)
        {
            invokeProvider.Invoke();
        }
        else
        {
            button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        }

        PumpDispatcher(button.Dispatcher);
    }

    public static void ClickToggle(ToggleButton toggle)
    {
        if (!toggle.IsEnabled)
            throw new Xunit.Sdk.XunitException($"ToggleButton '{toggle.Name}' ('{ExtractText(toggle)}') is disabled.");

        if (toggle is RadioButton rb)
        {
            var radioPeer = new RadioButtonAutomationPeer(rb);
            if (radioPeer.GetPattern(PatternInterface.SelectionItem) is ISelectionItemProvider selProvider)
            {
                selProvider.Select();
            }
            else
            {
                rb.IsChecked = true;
                rb.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            }
            PumpDispatcher(rb.Dispatcher);
            return;
        }

        var peer = new ToggleButtonAutomationPeer(toggle);
        if (peer.GetPattern(PatternInterface.Toggle) is IToggleProvider toggleProvider)
        {
            toggleProvider.Toggle();
        }
        else
        {
            toggle.IsChecked = !(toggle.IsChecked ?? false);
            toggle.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        }

        PumpDispatcher(toggle.Dispatcher);
    }

    public static void PumpDispatcher(Dispatcher dispatcher, DispatcherPriority priority = DispatcherPriority.Background)
    {
        var frame = new DispatcherFrame();
        dispatcher.BeginInvoke(priority, new DispatcherOperationCallback(_ =>
        {
            frame.Continue = false;
            return null;
        }), null);
        Dispatcher.PushFrame(frame);
    }

    public static void PumpRender(Window window)
    {
        window.UpdateLayout();
        PumpDispatcher(window.Dispatcher, DispatcherPriority.Loaded);
        window.UpdateLayout();
        PumpDispatcher(window.Dispatcher, DispatcherPriority.Render);
        PumpDispatcher(window.Dispatcher, DispatcherPriority.Background);
    }

    public static async System.Threading.Tasks.Task WaitUntilAsync(
        Dispatcher dispatcher,
        Func<bool> condition,
        int timeoutMs = 4000,
        int pollMs = 25)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            PumpDispatcher(dispatcher);
            if (condition())
                return;
            await System.Threading.Tasks.Task.Delay(pollMs);
        }
    }

    public static IEnumerable<DependencyObject> EnumerateTree(DependencyObject root)
    {
        var visited = new HashSet<DependencyObject>(ReferenceEqualityComparer.Instance);
        var queue = new Queue<DependencyObject>();

        if (visited.Add(root))
            queue.Enqueue(root);

        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            yield return current;

            if (current is Visual || current is System.Windows.Media.Media3D.Visual3D)
            {
                int count = VisualTreeHelper.GetChildrenCount(current);
                for (int i = 0; i < count; i++)
                {
                    var child = VisualTreeHelper.GetChild(current, i);
                    if (child is not null && visited.Add(child))
                        queue.Enqueue(child);
                }
            }

            foreach (var logicalChild in LogicalTreeHelper.GetChildren(current))
            {
                if (logicalChild is DependencyObject dep && visited.Add(dep))
                    queue.Enqueue(dep);
            }
        }
    }
}
