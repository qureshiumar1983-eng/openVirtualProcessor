using OpenVP.Server;

if (args.Contains("--healthcheck")) return HealthCheck.Run(args);
if (args.Length > 0 && args[0] == "test") return TestCommand.Run(args[1..]);
if (args.Length > 0 && args[0] == "fuzz") return FuzzCommand.Run(args[1..]);
if (args.Length > 0 && args[0] == "mutate") return MutateCommand.Run(args[1..]);
if (args.Length > 0 && args[0] == "repro") return ReproCommand.Run(args[1..]);
if (args.Length > 0 && args[0] == "soak") return StabilityCommand.Soak(args[1..]);
if (args.Length > 0 && args[0] == "grade") return StabilityCommand.Grade(args[1..]);
if (args.Length > 0 && args[0] == "hub") return HubCommand.Run(args[1..]);
OpenVpServer.Create(args).Run();
return 0;

public partial class Program { }
