using Reelshelf.Stream;

// The on-demand H.264 stream service: HLS and MP4 downloads for devices that can't decode the AV1 originals.
WebApplicationBuilder builder = WebApplication.CreateBuilder(args);
builder.AddStream();

WebApplication app = builder.Build();
app.MapStream();
app.Run();
