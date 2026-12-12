using ClinicBooking.Data;
using ClinicBooking.Models;
using ClinicBooking.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace ClinicBooking.Tests;

public class AuthenticationTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly ServiceProvider _provider;
    private readonly AppDbContext _db;
    private readonly UserManager<IdentityUser> _userManager;
    private readonly RoleManager<IdentityRole> _roleManager;
    private readonly AccountService _accountService;

    public AuthenticationTests()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<AppDbContext>(o => o.UseSqlite(_connection));
        services.AddIdentityCore<IdentityUser>(o =>
            {
                o.User.RequireUniqueEmail = true;
                o.Lockout.MaxFailedAccessAttempts = 5;
                o.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
                o.Lockout.AllowedForNewUsers = true;
            })
            .AddRoles<IdentityRole>()
            .AddEntityFrameworkStores<AppDbContext>();
        services.AddSingleton<TimeProvider>(
            new FakeTimeProvider(new DateTimeOffset(2026, 12, 11, 2, 0, 0, TimeSpan.Zero)));
        services.AddSingleton(sp => ClinicClock.Create(sp.GetRequiredService<TimeProvider>()));
        services.AddScoped<AccountService>();

        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["SeedUsers:AdminPassword"] = "Admin#Pass123",
                ["SeedUsers:StaffPassword"] = "Staff#Pass123"
            })
            .Build();
        services.AddSingleton<IConfiguration>(config);

        _provider = services.BuildServiceProvider();
        _db = _provider.GetRequiredService<AppDbContext>();
        _db.Database.EnsureCreated();

        _userManager = _provider.GetRequiredService<UserManager<IdentityUser>>();
        _roleManager = _provider.GetRequiredService<RoleManager<IdentityRole>>();
        _accountService = _provider.GetRequiredService<AccountService>();
    }

    [Fact]
    public async Task IdentitySeeder_SeedsRolesAndAccounts_WhenPasswordsProvided()
    {
        await IdentitySeeder.SeedAsync(_provider);

        foreach (var role in Roles.All)
        {
            Assert.True(await _roleManager.RoleExistsAsync(role));
        }

        var admin = await _userManager.FindByEmailAsync(IdentitySeeder.DemoAdminEmail);
        var staff = await _userManager.FindByEmailAsync(IdentitySeeder.DemoStaffEmail);

        Assert.NotNull(admin);
        Assert.NotNull(staff);
        Assert.True(await _userManager.IsInRoleAsync(admin, Roles.Admin));
        Assert.True(await _userManager.IsInRoleAsync(staff, Roles.Staff));
    }

    [Fact]
    public async Task IdentitySeeder_SkipsAccounts_WhenPasswordsMissing()
    {
        using var conn = new SqliteConnection("Data Source=:memory:");
        conn.Open();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<AppDbContext>(o => o.UseSqlite(conn));
        services.AddIdentityCore<IdentityUser>()
            .AddRoles<IdentityRole>()
            .AddEntityFrameworkStores<AppDbContext>();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());

        using var sp = services.BuildServiceProvider();
        sp.GetRequiredService<AppDbContext>().Database.EnsureCreated();

        await IdentitySeeder.SeedAsync(sp);

        var roles = sp.GetRequiredService<RoleManager<IdentityRole>>();
        var users = sp.GetRequiredService<UserManager<IdentityUser>>();

        Assert.True(await roles.RoleExistsAsync(Roles.Admin));
        Assert.Null(await users.FindByEmailAsync(IdentitySeeder.DemoAdminEmail));
        Assert.Null(await users.FindByEmailAsync(IdentitySeeder.DemoStaffEmail));
    }

    [Fact]
    public async Task RegisterPatientAsync_CreatesLinkedPatientAndAssignsPatientRole()
    {
        await IdentitySeeder.SeedAsync(_provider);

        var result = await _accountService.RegisterPatientAsync(new RegisterPatientRequest(
            "Elena", "Vega", "elena.vega@example.com", "555-0190", new DateOnly(1993, 4, 10), "Patient#Pass1"));

        Assert.True(result.Success);
        Assert.NotNull(result.User);
        Assert.True(await _userManager.IsInRoleAsync(result.User, Roles.Patient));

        var patient = await _db.Patients.SingleOrDefaultAsync(p => p.Email == "elena.vega@example.com");
        Assert.NotNull(patient);
        Assert.Equal(result.User.Id, patient.UserId);
    }

    [Fact]
    public async Task RegisterPatientAsync_DoesNotAutoLinkExistingPatientEmail()
    {
        await IdentitySeeder.SeedAsync(_provider);

        // liam.carter@example.com is seeded in Patients with UserId = null
        var result = await _accountService.RegisterPatientAsync(new RegisterPatientRequest(
            "Liam", "Carter", "LIAM.CARTER@example.com", "555-0101", new DateOnly(1988, 3, 14), "Patient#Pass1"));

        Assert.False(result.Success);
        Assert.Contains("contact the clinic", result.Error);
        Assert.Null(await _userManager.FindByEmailAsync("liam.carter@example.com"));

        var liam = await _db.Patients.SingleAsync(p => p.Id == 1);
        Assert.Null(liam.UserId);
    }

    [Fact]
    public async Task StaffLinking_CreatesAndLinksLoginForExistingPatient_AndBlocksStaffAccountLinking()
    {
        await IdentitySeeder.SeedAsync(_provider);

        var staffLinkAttempt = await _accountService.LinkExistingUserToPatientAsync(1, IdentitySeeder.DemoStaffEmail);
        Assert.False(staffLinkAttempt.Success);
        Assert.Contains("Admin or Staff", staffLinkAttempt.Error);

        var linked = await _accountService.CreateAndLinkPatientLoginAsync(1, "Patient#Pass1");
        Assert.True(linked.Success);
        Assert.NotNull(linked.User);

        var liam = await _db.Patients.AsNoTracking().SingleAsync(p => p.Id == 1);
        Assert.Equal(linked.User.Id, liam.UserId);
    }

    [Fact]
    public async Task Lockout_TriggersAfterFiveFailedAttempts()
    {
        await IdentitySeeder.SeedAsync(_provider);
        var admin = await _userManager.FindByEmailAsync(IdentitySeeder.DemoAdminEmail);
        Assert.NotNull(admin);

        for (var i = 0; i < 4; i++)
        {
            await _userManager.AccessFailedAsync(admin);
            Assert.False(await _userManager.IsLockedOutAsync(admin));
        }

        await _userManager.AccessFailedAsync(admin);
        Assert.True(await _userManager.IsLockedOutAsync(admin));
    }

    public void Dispose()
    {
        _provider.Dispose();
        _connection.Dispose();
    }
}
