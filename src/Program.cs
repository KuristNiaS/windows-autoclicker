using System;
using System.Reflection;
using System.Windows.Forms;

[assembly: AssemblyTitle("AutoClicker")]
[assembly: AssemblyDescription("Windows 多点连点器")]
[assembly: AssemblyProduct("AutoClicker")]
[assembly: AssemblyVersion("1.0.0.0")]
[assembly: AssemblyFileVersion("1.0.0.0")]

namespace DesktopAutoClicker
{
    internal static class Program
    {
        [STAThread]
        private static void Main()
        {
            try
            {
                ClickerWindow.Run();
            }
            catch (Exception error)
            {
                MessageBox.Show(error.Message, "多点连点器", MessageBoxButtons.OK, MessageBoxIcon.Error);
                Environment.ExitCode = 1;
            }
        }
    }
}
