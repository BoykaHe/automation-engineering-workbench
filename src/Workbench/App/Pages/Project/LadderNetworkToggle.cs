using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls.Primitives;
using TiaOpenness.Gui.Localization;
using TiaOpenness.Gui.ViewModels;

namespace TiaOpenness.Gui.Views;

/// <summary>
/// The collapse button of a network header. Assistive technology sees expand/collapse rather than on/off, and a name that
/// says what activating it does to which network, in the current language.
/// </summary>
public sealed class LadderNetworkToggle : ToggleButton
{
    public static readonly DependencyProperty AccessibleNameProperty = DependencyProperty.Register(nameof(AccessibleName), typeof(string),
        typeof(LadderNetworkToggle), new PropertyMetadata(""));

    public LadderNetworkToggle()
    {
        DataContextChanged += (_, _) => Refresh();
        Loaded += (_, _) => { Loc.Current.PropertyChanged += OnLanguage; Refresh(); ShowCollapsed(null); };
        Click += (_, _) => ShowCollapsed(IsChecked == true);
        Unloaded += (_, _) => Loc.Current.PropertyChanged -= OnLanguage;
    }

    /// <summary>"Collapse network 3" while expanded, "Expand network 3" while collapsed.</summary>
    public string AccessibleName { get => (string)GetValue(AccessibleNameProperty); private set => SetValue(AccessibleNameProperty, value); }

    internal bool Collapsed => IsChecked == true;

    // The viewport of the view remembers the collapsed networks. The header keeps the number, the name and, for a network that could
    // not be drawn, its warning.
    private void ShowCollapsed(bool? collapsed)
    {
        if (DataContext is not ProjectLadderNetwork network || LadderViewport.GetViewport(this) is not { } view) return;
        if (collapsed is bool value) view.SetCollapsed(network, value);
        IsChecked = view.IsCollapsed(network);
        if (FindName("NetworkIssue") is UIElement issue)
            issue.Visibility = IsChecked == true && network.DiagramUnavailable ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnLanguage(object? sender, PropertyChangedEventArgs e) => Refresh();

    private void Refresh()
    {
        string network = DataContext is ProjectLadderNetwork { } item ? item.Number > 0 ? item.NumberLabel : item.Title : "";
        AccessibleName = Collapsed ? Loc.Current.T("Project.LadderExpandNetwork", network) : Loc.Current.T("Project.LadderCollapseNetwork", network);
    }

    protected override void OnChecked(RoutedEventArgs e)
    {
        base.OnChecked(e);
        Changed(ExpandCollapseState.Expanded, ExpandCollapseState.Collapsed);
    }

    protected override void OnUnchecked(RoutedEventArgs e)
    {
        base.OnUnchecked(e);
        Changed(ExpandCollapseState.Collapsed, ExpandCollapseState.Expanded);
    }

    private void Changed(ExpandCollapseState before, ExpandCollapseState after)
    {
        Refresh();
        UIElementAutomationPeer.FromElement(this)?.RaisePropertyChangedEvent(ExpandCollapsePatternIdentifiers.ExpandCollapseStateProperty, before, after);
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

    // Expanding or collapsing through automation goes through the same click as the mouse and keyboard.
    private sealed class Peer(LadderNetworkToggle owner) : ToggleButtonAutomationPeer(owner), IExpandCollapseProvider
    {
        public override object? GetPattern(PatternInterface pattern) => pattern switch
        {
            PatternInterface.ExpandCollapse => this,
            PatternInterface.Toggle => null,
            _ => base.GetPattern(pattern),
        };

        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Button;

        public ExpandCollapseState ExpandCollapseState => owner.Collapsed ? ExpandCollapseState.Collapsed : ExpandCollapseState.Expanded;
        public void Expand() { if (owner.Collapsed) owner.OnClick(); }
        public void Collapse() { if (!owner.Collapsed) owner.OnClick(); }
    }
}
