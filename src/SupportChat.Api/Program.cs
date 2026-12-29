using System.Text.Json.Serialization;
using SupportChat.Api.Hubs;
using SupportChat.Api.Services;
using SupportChat.Infrastructure.Persistence;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddSupportChatInfrastructure(builder.Configuration);
builder.Services.AddScoped<IChatService, ChatService>();
builder.Services.AddHttpClient();
builder.Services.AddSingleton<IAutoReplyService, AutoReplyService>();

builder.Services.AddControllers()
    .AddJsonOptions(options =>
    {
        options.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter());
    });

builder.Services.AddSignalR()
    .AddJsonProtocol(options =>
    {
        options.PayloadSerializerOptions.Converters.Add(new JsonStringEnumConverter());
    });

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(options =>
{
    options.SwaggerDoc("v1", new()
    {
        Title = "SupportChat API — Hệ thống chat hỗ trợ trực tuyến",
        Version = "v1",
        Description = "REST API + SignalR Hub (/hubs/chat) + RabbitMQ Event Pipeline cho Đề tài 16."
    });
});

builder.Services.AddCors(options =>
{
    options.AddDefaultPolicy(policy =>
    {
        policy.AllowAnyHeader()
              .AllowAnyMethod()
              .SetIsOriginAllowed(_ => true)
              .AllowCredentials();
    });
});

var app = builder.Build();

await app.Services.EnsureSupportChatDatabaseAsync();

app.UseCors();
app.UseDefaultFiles();
app.UseStaticFiles();

app.UseSwagger();
app.UseSwaggerUI(options =>
{
    options.SwaggerEndpoint("/swagger/v1/swagger.json", "SupportChat API v1");
    options.RoutePrefix = "swagger";
});

app.MapControllers();
app.MapHub<ChatHub>("/hubs/chat");

app.Run();
