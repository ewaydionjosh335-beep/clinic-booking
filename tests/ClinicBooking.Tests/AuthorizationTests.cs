using System.Reflection;
using System.Security.Claims;
using ClinicBooking.Data;
using ClinicBooking.Models;
using ClinicBooking.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace ClinicBooking.Tests;

public class AuthorizationTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly AppDbContext _db;
    private readonly ClinicClock _clock;
    private readonly PatientService _patientService;
    private readonly DoctorService _doctorService;
    private readonly ClinicServiceCatalog _serviceCatalog;
    private readonly AvailabilityService _availabilityService;
    private readonly AppointmentService _appointmentService;

    private static readonly DateOnly FutureMonday = new(2026, 12, 14);

    public AuthorizationTests()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();

        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(_connection)
            .Options;

        _db = new AppDbContext(options);
        _db.Database.EnsureCreated();

        // Link seeded Patient 1 (Liam Carter) and Patient 2 (Maya Brooks) to fake Identity users.
        _db.Users.AddRange(
            new IdentityUser { Id = "user-p1", UserName = "liam.carter@example.com", Email = "liam.carter@example.com" },
            new IdentityUser { Id = "user-p2", UserName = "maya.brooks@example.com", Email = "maya.brooks@example.com" });
        _db.SaveChanges();

        var p1 = _db.Patients.Single(p => p.Id == 1);
        var p2 = _db.Patients.Single(p => p.Id == 2);
        p1.UserId = "user-p1";
        p2.UserId = "user-p2";
        _db.SaveChanges();

        _clock = ClinicClock.Create(new FakeTimeProvider(new DateTimeOffset(2026, 12, 7, 0, 0, 0, TimeSpan.Zero)));
        _patientService = new PatientService(_db, _clock);
        _doctorService = new DoctorService(_db);
        _serviceCatalog = new ClinicServiceCatalog(_db);
        _availabilityService = new AvailabilityService(_db, _clock);
        _appointmentService = new AppointmentService(
            _db,
            _availabilityService,
            new NoOpEmailService(),
            _clock,
            NullLogger<AppointmentService>.Instance);
    }

    [Theory]
    [InlineData(typeof(Pages.Doctors.CreateModel), Roles.Admin)]
    [InlineData(typeof(Pages.Doctors.EditModel), Roles.Admin)]
    [InlineData(typeof(Pages.Doctors.DeleteModel), Roles.Admin)]
    [InlineData(typeof(Pages.Doctors.ScheduleModel), Roles.Admin)]
    [InlineData(typeof(Pages.Holidays.IndexModel), Roles.Admin)]
    [InlineData(typeof(Pages.ClinicServices.IndexModel), Roles.Admin)]
    [InlineData(typeof(Pages.ClinicServices.CreateModel), Roles.Admin)]
    [InlineData(typeof(Pages.ClinicServices.EditModel), Roles.Admin)]
    [InlineData(typeof(Pages.Staff.IndexModel), Roles.Admin)]
    [InlineData(typeof(Pages.Staff.CreateModel), Roles.Admin)]
    [InlineData(typeof(Pages.DoctorAccounts.IndexModel), Roles.Admin)]
    [InlineData(typeof(Pages.DoctorAccounts.CreateModel), Roles.Admin)]
    [InlineData(typeof(Pages.Reports.IndexModel), Roles.Admin)]
    [InlineData(typeof(Pages.Doctors.IndexModel), Roles.AdminOrStaff)]
    [InlineData(typeof(Pages.Doctors.DetailsModel), Roles.AdminOrStaff)]
    [InlineData(typeof(Pages.Patients.IndexModel), Roles.AdminOrStaff)]
    [InlineData(typeof(Pages.Patients.CreateModel), Roles.AdminOrStaff)]
    [InlineData(typeof(Pages.Patients.DeleteModel), Roles.AdminOrStaff)]
    [InlineData(typeof(Pages.Patients.LinkAccountModel), Roles.AdminOrStaff)]
    [InlineData(typeof(Pages.Appointments.EditModel), Roles.AdminOrStaff)]
    [InlineData(typeof(Pages.Calendar.IndexModel), Roles.AdminStaffOrDoctor)]
    [InlineData(typeof(Pages.Queue.IndexModel), Roles.AdminStaffOrDoctor)]
    [InlineData(typeof(Pages.Appointments.CreateModel), Roles.AdminStaffOrPatient)]
    [InlineData(typeof(Pages.Appointments.RescheduleModel), Roles.AdminStaffOrPatient)]
    [InlineData(typeof(Pages.Patients.DetailsModel), Roles.AdminStaffOrPatient)]
    [InlineData(typeof(Pages.Patients.EditModel), Roles.AdminStaffOrPatient)]
    [InlineData(typeof(Pages.Account.FamilyModel), Roles.Patient)]
    [InlineData(typeof(Pages.Waitlist.IndexModel), Roles.Patient)]
    public void PageModels_HaveExpectedAuthorizeRoles(Type pageModelType, string expectedRoles)
    {
        var attr = pageModelType.GetCustomAttribute<AuthorizeAttribute>();
        Assert.NotNull(attr);
        Assert.Equal(expectedRoles, attr.Roles);
    }

    [Theory]
    [InlineData(typeof(Pages.Account.LoginModel))]
    [InlineData(typeof(Pages.Account.RegisterModel))]
    [InlineData(typeof(Pages.ErrorModel))]
    public void AnonymousPages_HaveAllowAnonymousAttribute(Type pageModelType)
    {
        Assert.NotNull(pageModelType.GetCustomAttribute<AllowAnonymousAttribute>());
    }

    [Fact]
    public async Task Patient_CannotViewOrEditAnotherPatient_AndTamperedFormIdIsIgnored()
    {
        var patient1User = MakePrincipal("user-p1", Roles.Patient);

        var details = AttachContext(new Pages.Patients.DetailsModel(_patientService), patient1User);
        Assert.IsType<ForbidResult>(await details.OnGetAsync(2));
        Assert.IsType<PageResult>(await details.OnGetAsync(1));

        var edit = AttachContext(new Pages.Patients.EditModel(_patientService, _clock), patient1User);
        Assert.IsType<ForbidResult>(await edit.OnGetAsync(2));
        Assert.IsType<ForbidResult>(await edit.OnPostAsync(2));

        // Tamper with posted Patient.Id = 2 while posting to own route /Patients/Edit/1
        edit.Patient = new Patient
        {
            Id = 2,
            FirstName = "LiamUpdated",
            LastName = "Carter",
            Email = "liam.carter@example.com",
            Phone = "555-0101",
            DateOfBirth = new DateOnly(1988, 3, 14)
        };
        var postResult = await edit.OnPostAsync(1);
        Assert.IsType<RedirectToPageResult>(postResult);

        var p1 = await _db.Patients.AsNoTracking().SingleAsync(p => p.Id == 1);
        var p2 = await _db.Patients.AsNoTracking().SingleAsync(p => p.Id == 2);
        Assert.Equal("LiamUpdated", p1.FirstName);
        Assert.Equal("Maya", p2.FirstName);
    }

    [Fact]
    public async Task Patient_BookingAppointment_NeverTrustsPostedPatientId()
    {
        var patient1User = MakePrincipal("user-p1", Roles.Patient);
        var create = AttachContext(
            new Pages.Appointments.CreateModel(
                _appointmentService, _availabilityService, _patientService, _doctorService, _serviceCatalog, _clock),
            patient1User);

        // Simulate ASP.NET Core fallback unprefixed ModelState errors for unbound [BindProperty] Appointment.
        create.ModelState.AddModelError("PatientId", "Please select a patient.");
        create.ModelState.AddModelError("DoctorId", "Please select a doctor.");
        create.ModelState.AddModelError("Reason", "The Reason field is required.");

        // Tamper with posted Appointment.PatientId = 2 while submitting patient slot booking
        create.Appointment = new Appointment { PatientId = 2 };
        create.PatientBooking = new Pages.Appointments.CreateModel.PatientSlotBookingInput
        {
            ServiceId = 1, // General Consultation (30 min)
            DoctorId = 1,
            Date = FutureMonday,
            SlotStart = FutureMonday.ToDateTime(new TimeOnly(10, 0)).ToString("yyyy-MM-ddTHH:mm"),
            Reason = "Annual checkup"
        };

        var result = await create.OnPostAsync();
        Assert.IsType<RedirectToPageResult>(result);

        var saved = await _db.Appointments.AsNoTracking().SingleAsync();
        Assert.Equal(1, saved.PatientId);
        Assert.Equal(1, saved.ClinicServiceId);
        Assert.Equal(FutureMonday.ToDateTime(new TimeOnly(10, 0)), saved.StartTime);
        Assert.Equal(FutureMonday.ToDateTime(new TimeOnly(10, 30)), saved.EndTime);
    }

    [Fact]
    public async Task Patient_CannotAccessModifyOrCompleteOtherPatientsAppointments()
    {
        // Seed an appointment owned by Patient 2 (Maya) and one owned by Patient 1 (Liam)
        var mayaAppt = new Appointment
        {
            PatientId = 2,
            DoctorId = 1,
            StartTime = FutureMonday.ToDateTime(new TimeOnly(9, 0)),
            EndTime = FutureMonday.ToDateTime(new TimeOnly(9, 30)),
            Reason = "Maya private visit"
        };
        var liamAppt = new Appointment
        {
            PatientId = 1,
            DoctorId = 2,
            StartTime = FutureMonday.ToDateTime(new TimeOnly(11, 0)),
            EndTime = FutureMonday.ToDateTime(new TimeOnly(11, 30)),
            Reason = "Liam visit"
        };
        Assert.True((await _appointmentService.CreateAsync(mayaAppt)).Success);
        Assert.True((await _appointmentService.CreateAsync(liamAppt)).Success);

        var patient1User = MakePrincipal("user-p1", Roles.Patient);

        // Index only returns Patient 1's appointment
        var index = AttachContext(
            new Pages.Appointments.IndexModel(_appointmentService, _doctorService, _patientService),
            patient1User);
        Assert.IsType<PageResult>(await index.OnGetAsync());
        Assert.Single(index.Appointments);
        Assert.Equal(liamAppt.Id, index.Appointments[0].Id);

        // Cannot complete, confirm, decline, or mark no-show on any appointment (even own)
        Assert.IsType<ForbidResult>(await index.OnPostCompleteAsync(liamAppt.Id));
        Assert.IsType<ForbidResult>(await index.OnPostConfirmAsync(liamAppt.Id));
        Assert.IsType<ForbidResult>(await index.OnPostMarkNoShowAsync(liamAppt.Id));
        var details = AttachContext(
            new Pages.Appointments.DetailsModel(_appointmentService, _patientService, _clock),
            patient1User);
        Assert.IsType<ForbidResult>(await details.OnPostCompleteAsync(liamAppt.Id));
        Assert.IsType<ForbidResult>(await details.OnPostConfirmAsync(liamAppt.Id));
        Assert.IsType<ForbidResult>(await details.OnPostDeclineAsync(liamAppt.Id));
        Assert.IsType<ForbidResult>(await details.OnPostMarkNoShowAsync(liamAppt.Id));

        // Cannot view, cancel, or reschedule Patient 2's appointment
        Assert.IsType<ForbidResult>(await details.OnGetAsync(mayaAppt.Id));
        Assert.IsType<ForbidResult>(await details.OnPostCancelAsync(mayaAppt.Id));
        Assert.IsType<ForbidResult>(await index.OnPostCancelAsync(mayaAppt.Id));

        var reschedule = AttachContext(
            new Pages.Appointments.RescheduleModel(_appointmentService, _availabilityService, _patientService, _clock),
            patient1User);
        Assert.IsType<ForbidResult>(await reschedule.OnGetAsync(mayaAppt.Id));
        reschedule.Id = mayaAppt.Id;
        reschedule.StartTime = FutureMonday.ToDateTime(new TimeOnly(14, 0));
        reschedule.EndTime = FutureMonday.ToDateTime(new TimeOnly(14, 30));
        Assert.IsType<ForbidResult>(await reschedule.OnPostAsync(mayaAppt.Id));
    }

    [Fact]
    public async Task Patient_CanOnlyRescheduleOrCancelFutureAppointments()
    {
        var pastAppt = new Appointment
        {
            BookingReference = AppointmentService.GenerateBookingReference(),
            PatientId = 1,
            DoctorId = 1,
            StartTime = new DateTime(2026, 12, 10, 9, 0, 0),
            EndTime = new DateTime(2026, 12, 10, 9, 30, 0),
            Reason = "Past visit",
            Status = AppointmentStatus.Confirmed,
            CreatedAt = _clock.UtcNow
        };
        _db.Appointments.Add(pastAppt);
        await _db.SaveChangesAsync();

        var referenceNow = new DateTime(2026, 12, 11, 10, 0, 0);

        var cancelResult = await _appointmentService.CancelAsync(pastAppt.Id, isPatientActor: true, now: referenceNow);
        Assert.False(cancelResult.Success);
        Assert.Contains("future appointments", cancelResult.Error);

        var reschedResult = await _appointmentService.RescheduleAsync(
            pastAppt.Id,
            new DateTime(2026, 12, 14, 10, 0, 0),
            new DateTime(2026, 12, 14, 10, 30, 0),
            isPatientActor: true,
            now: referenceNow);
        Assert.False(reschedResult.Success);
        Assert.Contains("future appointments", reschedResult.Error);

        // Staff/Admin can still cancel a scheduled appointment
        var staffCancel = await _appointmentService.CancelAsync(pastAppt.Id, isPatientActor: false, now: referenceNow);
        Assert.True(staffCancel.Success);
    }

    [Fact]
    public async Task ConflictMessage_ForPatient_ShowsTimeOnly_NeverOtherPatientDetails()
    {
        var mayaAppt = new Appointment
        {
            PatientId = 2,
            DoctorId = 1,
            StartTime = FutureMonday.ToDateTime(new TimeOnly(9, 0)),
            EndTime = FutureMonday.ToDateTime(new TimeOnly(9, 30)),
            Reason = "Sensitive visit"
        };
        Assert.True((await _appointmentService.CreateAsync(mayaAppt)).Success);

        var liamAttempt = new Appointment
        {
            PatientId = 1,
            DoctorId = 1,
            StartTime = FutureMonday.ToDateTime(new TimeOnly(9, 15)),
            EndTime = FutureMonday.ToDateTime(new TimeOnly(9, 45)),
            Reason = "Checkup"
        };

        var result = await _appointmentService.CreateAsync(liamAttempt, isPatientActor: true);

        Assert.False(result.Success);
        Assert.True(result.IsConflict);
        Assert.Contains("09:00 to 09:30", result.Error);
        Assert.DoesNotContain("Maya", result.Error);
        Assert.DoesNotContain("Brooks", result.Error);
        Assert.DoesNotContain("Sensitive", result.Error);
    }

    private static ClaimsPrincipal MakePrincipal(string userId, string role) =>
        new(new ClaimsIdentity(
            [
                new Claim(ClaimTypes.NameIdentifier, userId),
                new Claim(ClaimTypes.Role, role)
            ],
            "TestAuth"));

    private static TPage AttachContext<TPage>(TPage page, ClaimsPrincipal user) where TPage : PageModel
    {
        var httpContext = new DefaultHttpContext { User = user };
        page.PageContext = new PageContext { HttpContext = httpContext };
        page.TempData = new TempDataDictionary(httpContext, new InMemoryTempDataProvider());
        return page;
    }

    public void Dispose()
    {
        _db.Dispose();
        _connection.Dispose();
    }

    private sealed class NoOpEmailService : IEmailService
    {
        public Task SendAsync(string toEmail, string toName, string subject, string body, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }

    private sealed class InMemoryTempDataProvider : ITempDataProvider
    {
        public IDictionary<string, object> LoadTempData(HttpContext context) => new Dictionary<string, object>();
        public void SaveTempData(HttpContext context, IDictionary<string, object> values) { }
    }
}
