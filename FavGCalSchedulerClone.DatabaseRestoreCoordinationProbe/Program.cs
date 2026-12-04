using FavGCalSchedulerClone.Core.Services;

if (args.Length != 2) return 2;
using var connection = DatabaseRestoreCoordination.EnterConnection(args[0]);
await File.WriteAllTextAsync(args[1], "connection-held");
await Task.Delay(Timeout.InfiniteTimeSpan);
return 0;
