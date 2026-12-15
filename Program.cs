using ClinicBooking.Data;
using ClinicBooking.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

// Add services to the container.
builder.Services.AddRazorPages(options =>
{
    options.Conventions.AuthorizeFolder("/");
    options.Conventions.AllowAnonymousToPage("/Account/Login");
    options.Conventions.AllowAnonymousToPage("/Account/Register");
    options.Conventions.AllowAnonymousToPage("/Account/AccessDenied");
    options.Conventions.AllowAnonymousToPage("/Error");
});
var rawConnectionString = builder.Configuration.GetConnectionString("DefaultConnection")
    ?? throw new InvalidOperationException("Connection string 'DefaultConnection' is not configured.");
var resolvedConnectionString = DatabaseStartupService.ResolveConnectionString(
    rawConnectionString,
    builder.Environment.ContentRootPath);

builder.Services.AddDbContext<AppDbContext>(options =>
    options.UseSqlite(resolvedConnectionString));

builder.Services.Configure<ClinicOptions>(builder.Configuration.GetSection(ClinicOptions.SectionName));
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<ClinicClock>();

builder.Services.AddIdentity<IdentityUser, IdentityRole>(options =>
    {
        options.User.RequireUniqueEmail = true;
        options.SignIn.RequireConfirmedAccount = false;
        options.Lockout.MaxFailedAccessAttempts = 5;
        options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
        options.Lockout.AllowedForNewUsers = true;
    })
    .AddEntityFrameworkStores<AppDbContext>()
    .AddDefaultTokenProviders();

builder.Services.ConfigureApplicationCookie(options =>
{
    options.LoginPath = "/Account/Login";
    options.LogoutPath = "/Account/Logout";
    options.AccessDeniedPath = "/Account/AccessDenied";
});

builder.Services.Configure<SmtpOptions>(builder.Configuration.GetSection(SmtpOptions.SectionName));
builder.Services.AddScoped<IEmailService, SmtpEmailService>();
builder.Services.AddScoped<NotificationPreferenceService>();
builder.Services.AddScoped<NotificationService>();
builder.Services.AddScoped<AccountService>();
builder.Services.AddScoped<StaffService>();
builder.Services.AddScoped<DoctorAccountService>();
builder.Services.AddScoped<PatientService>();
builder.Services.AddScoped<DoctorService>();
builder.Services.AddScoped<ClinicServiceCatalog>();
builder.Services.AddScoped<ServiceBookingRuleService>();
builder.Services.AddScoped<ScheduleService>();
builder.Services.AddScoped<AvailabilityService>();
builder.Services.AddScoped<FeedbackService>();
builder.Services.AddScoped<DoctorDirectoryService>();
builder.Services.AddScoped<CalendarService>();
builder.Services.AddScoped<QueueService>();
builder.Services.AddScoped<IcsCalendarService>();
builder.Services.AddScoped<WaitlistService>();
builder.Services.AddScoped<ReportService>();
builder.Services.AddScoped<AppointmentService>();
builder.Services.AddScoped<GroupSessionService>();
builder.Services.AddScoped<TelehealthService>();
builder.Services.AddScoped<PackageService>();
builder.Services.AddScoped<AppointmentReminderService>();
builder.Services.AddHostedService<AppointmentReminderBackgroundService>();

var app = builder.Build();

var isResetDemoCommand = args.Any(a => string.Equals(a, "--reset-demo-data", StringComparison.OrdinalIgnoreCase));
if (isResetDemoCommand)
{
    if (!app.Environment.IsDevelopment())
    {
        Console.Error.WriteLine("Refusing to reset demo data outside the Development environment.");
        Environment.ExitCode = 1;
        return;
    }

    var hasConfirmFlag = args.Any(a =>
        string.Equals(a, "--confirm", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(a, "--yes", StringComparison.OrdinalIgnoreCase));

    if (!hasConfirmFlag)
    {
        Console.WriteLine("This Development-only command will back up your SQLite database, clear existing appointments/schedules/leaves/holidays, and re-seed fresh demo data.");
        Console.Write("Type RESET to confirm: ");
        var confirmation = Console.ReadLine()?.Trim();
        if (!string.Equals(confirmation, "RESET", StringComparison.Ordinal))
        {
            Console.WriteLine("Demo data reset cancelled. No changes were made.");
            return;
        }
    }

    await DatabaseStartupService.MigrateWithBackupAsync(
        app.Services,
        resolvedConnectionString,
        app.Environment.ContentRootPath);

    var resetResult = await DemoDataSeeder.ResetDemoDataAsync(
        app.Services,
        resolvedConnectionString,
        app.Environment.ContentRootPath);

    Console.WriteLine($"Backup created: {resetResult.BackupFilePath ?? "(none — non-file database)"}");
    Console.WriteLine(
        $"Demo data reset complete: {resetResult.SchedulesSeeded} schedule rows, " +
        $"{resetResult.LeavesSeeded} leave(s), {resetResult.HolidaysSeeded} holiday(s), " +
        $"{resetResult.AppointmentsSeeded} appointment(s), {resetResult.DependentsSeeded} dependent(s), " +
        $"{resetResult.WaitlistEntriesSeeded} waitlist entry(ies), {resetResult.GroupSessionsSeeded} group session(s), " +
        $"{resetResult.FeedbacksSeeded} feedback rating(s), and {resetResult.PackagesSeeded} patient package(s) seeded with fresh dates.");
    return;
}

if (app.Environment.IsDevelopment())
{
    await DatabaseStartupService.MigrateWithBackupAsync(
        app.Services,
        resolvedConnectionString,
        app.Environment.ContentRootPath);
}

await IdentitySeeder.SeedAsync(app.Services);
if (app.Environment.IsDevelopment())
{
    await DemoDataSeeder.SeedAsync(app.Services);
}

// Configure the HTTP request pipeline.
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error");
    // The default HSTS value is 30 days. You may want to change this for production scenarios, see https://aka.ms/aspnetcore-hsts.
    app.UseHsts();
}

app.UseHttpsRedirection();

app.UseRouting();

app.UseAuthentication();
app.UseAuthorization();

app.MapStaticAssets();
app.MapRazorPages()
   .WithStaticAssets();

app.Run();
