using Microsoft.EntityFrameworkCore;
using SportsManagement.Models;
using SportsManagement.Services;

var builder = WebApplication.CreateBuilder(args);

// Add services to the container.
builder.Services.AddControllersWithViews();
builder.Services.AddScoped<SportsManagement.Services.INotificationService,
                           SportsManagement.Services.NotificationService>();

// Automated reminders (Phase C)
builder.Services.AddScoped<ReminderRunner>();
builder.Services.AddHostedService<ReminderBackgroundService>();

// Database Connection
builder.Services.AddDbContext<ApplicationDbContext>(options =>
    options.UseSqlServer(builder.Configuration.GetConnectionString("DefaultConnection")));

// Phone OTP login
// Which channel sends the OTP?  Otp:Provider = MessageCentral | WhatsApp | Demo
var otpProvider = (builder.Configuration["Otp:Provider"] ?? "MessageCentral").Trim();
Console.WriteLine("OTP provider in use: " + otpProvider);
if (otpProvider.Equals("WhatsApp", StringComparison.OrdinalIgnoreCase))
    builder.Services.AddHttpClient<ISmsSender, WhatsAppOtpSender>();   // OTP on WhatsApp
else
    builder.Services.AddScoped<ISmsSender, DemoSmsSender>();           // free demo (OTP on screen)
builder.Services.AddHttpClient<MessageCentralClient>();                 // SMS via Message Central
builder.Services.AddScoped<OtpService>();

// Session (stores who is logged in)
builder.Services.AddDistributedMemoryCache();
builder.Services.AddSession(options =>
{
    options.IdleTimeout = TimeSpan.FromMinutes(30);
    options.Cookie.HttpOnly = true;
    options.Cookie.IsEssential = true;
});

var app = builder.Build();

// Adds a test coach (mobile 9876543210) automatically - Development only.
// Needs the Coaches table, so run Update-Database first.
if (app.Environment.IsDevelopment())
{
    try
    {
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        if (!db.Organizer.Any())
        {
            db.Organizer.Add(new Organizer { FullName = "Vikram Desai", Mobile = "9876543210", IsActive = true });
            db.SaveChanges();
        }
    }
    catch (Exception ex)
    {
        Console.WriteLine("Could not seed test coach (did you run Update-Database?): " + ex.Message);
    }
}

// Configure the HTTP request pipeline.
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Home/Error");
    // The default HSTS value is 30 days. You may want to change this for production scenarios, see https://aka.ms/aspnetcore-hsts.
    app.UseHsts();
}
app.UseHttpsRedirection();
app.UseRouting();
app.UseSession();          // must come before UseAuthorization
app.UseAuthorization();
app.MapStaticAssets();
// "/Venues" aur "/Venues/Create" ... ke liye. Default route ka action PublicHome hai,
// isliye bina is route ke "/Venues" 404 deta tha (VenuesController me PublicHome nahi hai).
app.MapControllerRoute(
    name: "venues",
    pattern: "Venues/{action=Index}/{id?}",
    defaults: new { controller = "Venues" })
.WithStaticAssets();

app.MapControllerRoute(
    name: "default",
    pattern: "{controller=Home}/{action=PublicHome}/{id?}")
.WithStaticAssets();
app.Run();