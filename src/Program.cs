using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Markup;

[assembly: AssemblyTitle("Floating Desktop")]
[assembly: AssemblyVersion("0.1.0.0")]
[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")]

static class Program
{
    public static readonly string Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "FloatingDesktop");

    [STAThread]
    static int Main(string[] args)
    {
        if (args.Length == 1 && args[0] == "--check") return Check();
        if (args.Length == 3 && args[0] == "--guard") return Guard(int.Parse(args[1]), int.Parse(args[2]));

        bool first;
        using (new Mutex(true, "FloatingDesktop", out first))
        {
            if (!first) return 0;
            Directory.CreateDirectory(Folder);
            int state = Taskbar.State();
            Process.Start(Assembly.GetExecutingAssembly().Location, "--guard " + Process.GetCurrentProcess().Id + " " + state);
            Taskbar.Hide();
            try
            {
                var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                app.Resources = (ResourceDictionary)XamlReader.Parse(MenuStyle);
                new TopBar().Show();
                new Dock().Show();
                app.Run();
            }
            finally { Taskbar.Restore(state); }
        }
        return 0;
    }

    /// A second copy that waits for the app to end, even by a crash, and then brings the normal taskbar back.
    static int Guard(int process, int state)
    {
        try { Process.GetProcessById(process).WaitForExit(); }
        catch (ArgumentException) { } // already gone
        Taskbar.Restore(state);
        return 0;
    }

    /// Checks the parts that can be wrong without anyone noticing. Run by build.cmd.
    static int Check()
    {
        bool ok = TopBar.DayMonth("M/d/yyyy") == "MM/dd" && TopBar.DayMonth("dd/MM/yyyy") == "dd/MM" && TopBar.DayMonth("yyyy-MM-dd") == "MM-dd" && TopBar.DayMonth("d.M.yyyy") == "dd.MM"
            && TopBar.Battery(100, false) == '\uE83F' && TopBar.Battery(0, false) == '\uE850' && TopBar.Battery(55, false) == '\uE855' && TopBar.Battery(100, true) == '\uEA93' && TopBar.Battery(94, true) == '\uE83E'
            && TopBar.Speaker(0) == '\uE74F' && TopBar.Speaker(0.2f) == '\uE993' && TopBar.Speaker(1) == '\uE995'
            && Weather.Describe(0) == "Sunny" && Weather.Describe(2) == "Partly cloudy" && Weather.Describe(65) == "Rain" && Weather.Describe(75) == "Snow" && Weather.Describe(81) == "Showers" && Weather.Describe(96) == "Storm"
            && Native.ShellPath("C:\\a.exe") == "C:\\a.exe" && Native.ShellPath("MSEdge") == "shell:AppsFolder\\MSEdge";
        return ok ? 0 : 1;
    }

    /// A flat button that only shows its shape under the mouse.
    public static Button Button(string name, object content, string hover, PlacementMode side, Action click)
    {
        var button = new Button { Content = content, ToolTip = name, Style = (Style)XamlReader.Parse(ButtonStyle.Replace("HOVER", hover)) };
        AutomationProperties.SetName(button, name);
        ToolTipService.SetPlacement(button, side); // away from the bar, so that nothing on it gets covered
        ContextMenuService.SetPlacement(button, side);
        button.Click += delegate { click(); };
        return button;
    }

    const string ButtonStyle = @"
<Style xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='Button'>
  <Setter Property='Focusable' Value='False'/>
  <Setter Property='Template'><Setter.Value>
    <ControlTemplate TargetType='Button'>
      <Border x:Name='shape' CornerRadius='8' Background='#01FFFFFF' Padding='{TemplateBinding Padding}'>
        <ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center'/>
      </Border>
      <ControlTemplate.Triggers>
        <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='shape' Property='Background' Value='HOVER'/></Trigger>
        <Trigger Property='IsPressed' Value='True'><Setter TargetName='shape' Property='Opacity' Value='0.6'/></Trigger>
      </ControlTemplate.Triggers>
    </ControlTemplate>
  </Setter.Value></Setter>
</Style>";

    const string MenuStyle = @"
<ResourceDictionary xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'>
  <Style TargetType='ContextMenu'>
    <Setter Property='Template'><Setter.Value>
      <ControlTemplate TargetType='ContextMenu'>
        <Border Background='#FAFBFD' BorderBrush='#22000000' BorderThickness='1' CornerRadius='8' Padding='4' Margin='10'>
          <Border.Effect><DropShadowEffect BlurRadius='14' ShadowDepth='3' Direction='270' Opacity='0.25'/></Border.Effect>
          <StackPanel IsItemsHost='True'/>
        </Border>
      </ControlTemplate>
    </Setter.Value></Setter>
  </Style>
  <Style TargetType='MenuItem'>
    <Setter Property='Template'><Setter.Value>
      <ControlTemplate TargetType='MenuItem'>
        <Border x:Name='shape' CornerRadius='5' Padding='12,7' Background='Transparent'><ContentPresenter ContentSource='Header'/></Border>
        <ControlTemplate.Triggers><Trigger Property='IsHighlighted' Value='True'><Setter TargetName='shape' Property='Background' Value='#12000000'/></Trigger></ControlTemplate.Triggers>
      </ControlTemplate>
    </Setter.Value></Setter>
  </Style>
  <Style TargetType='ToolTip'>
    <Setter Property='Template'><Setter.Value>
      <ControlTemplate TargetType='ToolTip'>
        <Border Background='#FAFBFD' BorderBrush='#22000000' BorderThickness='1' CornerRadius='5' Padding='9,5' Margin='4'><ContentPresenter/></Border>
      </ControlTemplate>
    </Setter.Value></Setter>
  </Style>
</ResourceDictionary>";

    public static MenuItem Item(string text, Action click)
    {
        var item = new MenuItem { Header = text };
        item.Click += delegate { click(); };
        return item;
    }

    public static MenuItem QuitItem()
    {
        return Item("Quit and bring back the taskbar", () => Application.Current.Shutdown());
    }
}
