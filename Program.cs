using BookCraft.Components;
using BookCraft.Services;

var builder = WebApplication.CreateBuilder(args);

var supabaseUrl = builder.Configuration["Supabase:Url"];
var supabaseKey = builder.Configuration["Supabase:AnonKey"];

if (string.IsNullOrWhiteSpace(supabaseUrl) || string.IsNullOrWhiteSpace(supabaseKey)
    || supabaseUrl.Contains("your-project-ref") || supabaseKey.StartsWith("your-"))
{
    throw new InvalidOperationException(
        "Supabase settings are missing. Fill in Supabase:Url and Supabase:AnonKey in appsettings.json.");
}

builder.Services.AddSingleton(new SupabaseOptions(supabaseUrl.TrimEnd('/'), supabaseKey));
builder.Services.AddHttpClient();
// Open Library responses are cached in memory (capped at ~40 MB of JSON text).
builder.Services.AddMemoryCache(o => o.SizeLimit = 40_000_000);
builder.Services.AddHttpClient<OpenLibraryService>(c =>
{
    c.BaseAddress = new Uri("https://openlibrary.org/");
    c.Timeout = TimeSpan.FromSeconds(10);
    // Open Library asks API clients to identify themselves.
    c.DefaultRequestHeaders.UserAgent.ParseAdd("BookCraft/1.0 (student project)");
});
builder.Services.AddScoped<AuthService>();
builder.Services.AddScoped<SupabaseClient>();
builder.Services.AddScoped<BookService>();
builder.Services.AddScoped<PicksService>();
builder.Services.AddScoped<ToastService>();

builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

var app = builder.Build();

if (!app.Environment.IsDevelopment())
{
    app.UseHsts();
}

app.UseStaticFiles();
app.UseAntiforgery();

app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

app.Run();
