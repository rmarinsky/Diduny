using System.Text;

namespace Diduny.Win.Cli;

public static class Program
{
    public static int Main(string[] args)
    {
        // Mac writes UTF-8 bytes to stdout; so does Windows, whatever the console code page.
        var utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        using var stdout = new StreamWriter(Console.OpenStandardOutput(), utf8) { AutoFlush = true };
        using var stderr = new StreamWriter(Console.OpenStandardError(), utf8) { AutoFlush = true };
        return CliApp.Run(args, CliEnvironment.Default(), stdout, stderr);
    }
}
