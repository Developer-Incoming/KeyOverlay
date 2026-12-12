using System;
using System.IO;

namespace KeyOverlay
{
    internal static class Program
    {
        private static void Main(string[] args)
        {
            try
            {
                using var window = new AppWindow();
                window.Run();
            }
            catch (Exception e)
            {
                Console.Error.WriteLine(e);
                try
                {
                    File.WriteAllText(
                        AppPaths.ResolveExistingOrDefault("ErrorMessage.txt"),
                        e.ToString());
                }
                catch
                {
                    // Ignore secondary logging failure.
                }
                throw;
            }
        }
    }
}
