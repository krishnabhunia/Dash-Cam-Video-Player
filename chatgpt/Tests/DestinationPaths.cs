using System.Diagnostics;
using Qubo;

internal static class DestinationPaths
{
    internal static void Run()
    {
        var test = Directory.CreateTempSubdirectory("qubo-dest-");
        var card = Directory.CreateDirectory(Path.Combine(test.FullName, "card"));
        var target = Path.Combine(card.FullName, "original.mp4");
        File.WriteAllText(target, "unchanged");
        var alias = Path.Combine(test.FullName, "alias");
        try {
            var psi = new ProcessStartInfo("powershell.exe") { UseShellExecute = false, CreateNoWindow = true };
            psi.Environment["QUBO_TEST_LINK"] = alias;
            psi.Environment["QUBO_TEST_TARGET"] = card.FullName;
            foreach (var arg in new[]{"-NoProfile","-NonInteractive","-Command", "New-Item -Path $env:QUBO_TEST_LINK -ItemType Junction -Target $env:QUBO_TEST_TARGET -ErrorAction Stop | Out-Null"}) psi.ArgumentList.Add(arg);
            using var junction = Process.Start(psi)!; junction.WaitForExit();
            if (junction.ExitCode != 0) throw new Exception("Could not create a test junction.");
            ExportLocation.CheckOutsideLibrary(card.FullName, Path.Combine(test.FullName, "export.mp4"));
            foreach (var path in new[]{target, Path.Combine(alias, "original.mp4")}) {
                try { ExportLocation.CheckOutsideLibrary(card.FullName, path); }
                catch (IOException ex) when (ex.Message.Contains("protect the originals")) { continue; }
                throw new Exception("The output would replace a recording.");
            }
            if (File.ReadAllText(target) != "unchanged") throw new Exception("Recording changed.");
        } finally {
            if (Directory.Exists(alias)) Directory.Delete(alias);
            test.Delete(true);
        }
    }
}
