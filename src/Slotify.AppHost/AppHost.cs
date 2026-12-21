using Slotify.AppHost;

var builder = DistributedApplication.CreateBuilder(args);

builder.AddSlotify();

builder.Build().Run();
