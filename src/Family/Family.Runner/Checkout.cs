using System.ComponentModel;
using System.Diagnostics;
using Family.Core;

namespace Family.Runner;

/// <summary>This FamilyPlanner checkout, and the programs run in it.</summary>
internal static class Checkout
{
    // Finds the checkout by walking up from this build's folder to the solution file.
    public static Result<string> Find() => Find(AppContext.BaseDirectory);

    private static Result<string> Find(string start)
    {
        for (DirectoryInfo? folder = new(start); folder is not null; folder = folder.Parent)
        {
            if (File.Exists(Path.Combine(folder.FullName, "FamilyPlanner.slnx")))
            {
                return folder.FullName;
            }
        }

        return new Error("family.checkout_not_found", $"No FamilyPlanner.slnx above {start}; run this from the checkout.");
    }

    // Runs a program with this console and returns its exit code.
    public static async Task<Result<int>> RunAsync(string program, string workingDirectory, params string[] arguments)
    {
        ProcessStartInfo start = new(program, arguments) { WorkingDirectory = workingDirectory };
        try
        {
            using Process process = Process.Start(start)!;
            await process.WaitForExitAsync();
            return process.ExitCode;
        }
        catch (Win32Exception exception)
        {
            return new Error("family.program_not_found", $"Could not start {program}: {exception.Message}");
        }
    }
}
