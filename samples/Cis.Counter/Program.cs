using Cis.Counter;
using Cis.Desktop;

// Automation is allowed: CIS_AUTOMATION=<socket> lets tools/Cis.Automate (or an agent) drive the window.
DesktopApp.Run(new CounterApp(), new DesktopOptions { AllowAutomation = true });
