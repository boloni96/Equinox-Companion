using System.Runtime.CompilerServices;
using EquinoxCompanion;
using ActionTaken = EquinoxCompanion.LoginRecoveryAction;
using Screen = EquinoxCompanion.LoginSurface;

internal static class LoginNetworkRecoveryTests
{
    [ModuleInitializer]
    internal static void Run()
    {
        int checks = 0;
        void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException("Login network recovery · " + message);
            ++checks;
        }
        const string queue = "The server is currently congested.\nPlayers in queue: 11.";
        const string lost = "Connection with the server was lost.";
        Check(LoginNetworkRecovery.IsQueue(queue), "recognize Arslang's queue");
        Check(!LoginNetworkRecovery.IsNetworkOk(queue, "Cancel") &&
              !LoginNetworkRecovery.IsNetworkOk(queue, "OK"), "never cancel an active queue");
        Check(LoginNetworkRecovery.IsNetworkOk(lost + "\n(90002)", "OK"), "disconnected");
        Check(LoginNetworkRecovery.IsNetworkOk("The lobby server connection has encountered an error.\r2002", " OK "), "lobby connection");
        Check(LoginNetworkRecovery.IsNetworkOk("The lobby server has encountered a problem.", "OK"), "lobby unavailable");
        Check(LoginNetworkRecovery.IsNetworkOk(lost + " [90006]", "OK"), "square brackets");
        foreach (string label in new[] { "Cancel", "Yes", "No", "", "OK Cancel" })
            Check(!LoginNetworkRecovery.IsNetworkOk(lost, label), "blocked button " + label);
        foreach (string other in new[] { "", "2002", "90002", "An authentication error has occurred.",
                     "All Worlds are currently undergoing maintenance.", "An error occurred while contacting the server. Exiting game.",
                     "The server is experiencing unusually heavy traffic.", "Cancel login for Arslang Tumet?",
                     lost + " Exiting game.", lost + " (123)", "Logging out character from a previous play session." })
            Check(!LoginNetworkRecovery.IsNetworkOk(other, "OK"), "unrelated message " + other);

        // Report 005244Z: confirmed, normal queue, long blank transition, then title.
        var start = DateTimeOffset.UnixEpoch;
        var run = new LoginNetworkRecovery();
        ActionTaken Tick(int second, Screen screen, bool confirmed = true) =>
            run.Observe(start.AddSeconds(second), confirmed, screen);
        Check(Tick(0, Screen.Title, false) == ActionTaken.Continue, "ordinary title routing");
        Check(Tick(1, Screen.Queue) == ActionTaken.Wait && Tick(34, Screen.Queue) == ActionTaken.Wait, "queue held");
        Check(Tick(35, Screen.None) == ActionTaken.Continue && Tick(176, Screen.None) == ActionTaken.Continue &&
              run.Attempts == 0, "blank interval leaves normal loading intact");
        for (int i = 177; i < 182; ++i)
            Check(Tick(i, Screen.Title) == ActionTaken.Wait, "title must settle");
        Check(Tick(182, Screen.Title) == ActionTaken.Retry && run.Attempts == 1, "retry before the recorded Stop");
        Check(Tick(183, Screen.Title, false) == ActionTaken.Continue, "resume normal verification");
        Check(Tick(184, Screen.NetworkOk) == ActionTaken.PressOk, "acknowledge once");
        run.Acknowledged(start.AddSeconds(184));
        Check(run.Attempts == 2 && run.RetryAt == start.AddSeconds(199), "shared second delay");
        Check(Tick(199, Screen.NetworkOk) == ActionTaken.Wait && Tick(200, Screen.None) == ActionTaken.Wait,
            "lingering dialog and blank screen");
        Check(Tick(201, Screen.Title) == ActionTaken.Wait && Tick(202, Screen.Blocked) == ActionTaken.Wait &&
              Tick(203, Screen.Title) == ActionTaken.Wait, "another modal interrupts readiness");
        Check(Tick(204, Screen.Title) == ActionTaken.Wait && Tick(205, Screen.Title) == ActionTaken.Retry &&
              !run.Pending && run.Attempts == 2, "OK and title are a single failure");
        Check(Tick(206, Screen.NetworkOk, false) == ActionTaken.PressOk, "pre-confirmation lobby failure");
        run.Acknowledged(start.AddSeconds(206));
        Check(run.RetryAt == start.AddSeconds(236) && run.Attempts == 3, "third delay");
        Check(Tick(234, Screen.List) == ActionTaken.Wait && Tick(235, Screen.List) == ActionTaken.Wait &&
              Tick(236, Screen.List) == ActionTaken.Retry, "settled list at deadline");
        Check(Tick(237, Screen.NetworkOk) == ActionTaken.Review, "fourth error left open");
        Check(Tick(238, Screen.Title) == ActionTaken.Wait && Tick(240, Screen.Title) == ActionTaken.Review, "title cannot bypass limit");

        run = new LoginNetworkRecovery();
        Check(Tick(0, Screen.NetworkOk) == ActionTaken.PressOk && run.Attempts == 0, "unsent click costs nothing");
        run.Acknowledged(start);
        Check(run.RetryAt == start.AddSeconds(5), "first delay");
        Check(Tick(1, Screen.List) == ActionTaken.Wait && Tick(2, Screen.Account) == ActionTaken.Wait &&
              Tick(3, Screen.Account) == ActionTaken.Wait && Tick(4, Screen.Account) == ActionTaken.Wait &&
              Tick(5, Screen.Account) == ActionTaken.Retry, "retry returns to account verification");
        Check(Tick(6, Screen.Title) == ActionTaken.Wait && Tick(50, Screen.Title) == ActionTaken.Wait &&
              run.Attempts == 1, "a gap in observations cannot prove a stable title");
        Check(Tick(51, Screen.List) == ActionTaken.Continue && Tick(52, Screen.DataCenter) == ActionTaken.Continue,
            "no automatic retry without an error or unexpected title");
        run = new LoginNetworkRecovery();
        Check(Tick(1, Screen.NetworkOk) == ActionTaken.PressOk, "retry belongs to its switch");
        run.Acknowledged(start.AddSeconds(1));
        run = new LoginNetworkRecovery();
        Check(Tick(20, Screen.Title, false) == ActionTaken.Continue && !run.Pending && run.Attempts == 0, "stop discards pending work");
        Check(Tick(21, Screen.Queue) == ActionTaken.Wait &&
              run.RenewWindow(start.AddSeconds(21), start.AddMinutes(3), true, ActionTaken.Wait),
              "confirmed long queue retains its operator");
        Check(Tick(22, Screen.Blocked) == ActionTaken.Wait &&
              !run.RenewWindow(start.AddSeconds(22), start.AddSeconds(25), true, ActionTaken.Wait),
              "unrelated modal cannot perpetuate the switch");
        Check(Tick(23, Screen.Title) == ActionTaken.Wait &&
              run.RenewWindow(start.AddSeconds(23), start.AddSeconds(25), true, ActionTaken.Wait) &&
              !run.RenewWindow(start.AddSeconds(24), start.AddSeconds(25), true, ActionTaken.Wait),
              "one extension for a late title");
        Check(Tick(24, Screen.NetworkOk) == ActionTaken.PressOk, "recognized late error");
        run.Acknowledged(start.AddSeconds(24));
        Check(Tick(25, Screen.None) == ActionTaken.Wait && Tick(26, Screen.NetworkOk) == ActionTaken.Wait &&
              Tick(29, Screen.NetworkOk) == ActionTaken.PressOk, "a second popup still respects backoff");
        run.Acknowledged(start.AddSeconds(29));
        Check(run.Attempts == 2 && run.RenewWindow(start.AddSeconds(29), start.AddSeconds(32), true, ActionTaken.Wait),
              "late second error has time to settle");
        Console.WriteLine($"PASS login network recovery · {checks} checks");
    }
}
