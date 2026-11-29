using ModderLords.Core.Launch;
using Xunit;

namespace ModderLords.Core.Tests;

public class BackgroundLaunchTests
{
    [Theory]
    [InlineData(new[] { "/singleplayer", "_MODULES_*Native*SandBoxCore*_MODULES_" }, "/singleplayer _MODULES_*Native*SandBoxCore*_MODULES_")]
    [InlineData(new[] { "--ml-test", @"C:\Users\A\App Data\run 1" }, @"--ml-test ""C:\Users\A\App Data\run 1""")]
    [InlineData(new[] { "" }, @"""""")]
    [InlineData(new[] { @"say ""hi""" }, @"""say \""hi\""""")]
    [InlineData(new[] { @"C:\folder with space\" }, @"""C:\folder with space\\""")]
    [InlineData(new[] { @"a\\b" }, @"a\\b")]
    public void CommandLine_quotes_as_ArgumentList_does(string[] arguments, string expected) =>
        Assert.Equal(expected, BackgroundLaunch.CommandLine(arguments));

    [Fact]
    public void CommandLine_splits_back_into_the_same_arguments()
    {
        if (!OperatingSystem.IsWindows()) return;
        string[] arguments = ["/singleplayer", @"C:\a b\", @"q""uote", "", @"\\server\share\x y", "plain"];
        Assert.Equal(arguments, Split("prog.exe " + BackgroundLaunch.CommandLine(arguments)).Skip(1));
    }

    private static string[] Split(string commandLine)
    {
        var argv = CommandLineToArgvW(commandLine, out var count);
        try
        {
            var result = new string[count];
            for (var i = 0; i < count; i++)
                result[i] = System.Runtime.InteropServices.Marshal.PtrToStringUni(System.Runtime.InteropServices.Marshal.ReadIntPtr(argv, i * IntPtr.Size))!;
            return result;
        }
        finally { LocalFree(argv); }
    }

    [System.Runtime.InteropServices.DllImport("shell32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern IntPtr CommandLineToArgvW(string commandLine, out int count);
    [System.Runtime.InteropServices.DllImport("kernel32.dll")] private static extern IntPtr LocalFree(IntPtr memory);
}
