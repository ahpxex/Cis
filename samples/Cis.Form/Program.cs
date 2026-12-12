using Cis.Desktop;
using Cis.Form;

// Automation is allowed: CIS_AUTOMATION=<socket> lets tools/Cis.Automate (or an agent) drive the window.
DesktopApp.Run(new FormApp(), new DesktopOptions { AllowAutomation = true });
