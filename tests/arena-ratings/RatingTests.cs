using System.Globalization;

// Everything here runs on made-up games and on a Classic card file made from the repository's own card facts (SyntheticClassic).
internal static class RatingTests
{
    internal static void Check(bool good, string message) { if (!good) throw new Exception(message); }

    private static int Main()
    {
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        string folder = Directory.CreateTempSubdirectory("arena-ratings-").FullName;
        try
        {
            string cards = Path.Combine(folder, "classic.xml");
            SyntheticClassic.Write(cards);
            SolverTests.Run();
            CommandTests.Run(folder, cards);
            // From here on the cards are loaded in this process.
            RatingPool.Load(cards);
            LogTests.Run(folder);
            ModelTests.Run(folder);
            return 0;
        }
        // Caught here, so that the folder is removed after a failure too.
        catch (Exception e) { Console.Error.WriteLine(e); return 1; }
        finally { Directory.Delete(folder, true); }
    }
}
