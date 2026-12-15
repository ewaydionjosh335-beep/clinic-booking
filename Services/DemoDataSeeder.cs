using ClinicBooking.Data;
using ClinicBooking.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace ClinicBooking.Services;

public record DemoResetResult(
    string? BackupFilePath,
    int SchedulesSeeded,
    int LeavesSeeded,
    int HolidaysSeeded,
    int AppointmentsSeeded,
    int DependentsSeeded = 0,
    int WaitlistEntriesSeeded = 0,
    int GroupSessionsSeeded = 0,
    int FeedbacksSeeded = 0,
    int PackagesSeeded = 0);

public static class DemoDataSeeder
{
    public const string DemoPatientEmail = "liam.carter@example.com";
    public const string DemoDoctorEmail = "clara.reyes@clinic.example";
    public const string DemoOnlineServiceName = "Online Telehealth Consultation";
    public const string DemoGroupServiceName = "Diabetes & Nutrition Group Workshop";
    public const string DemoStaffOnlyServiceName = "Staff-Booked Diagnostic Screening";
    public const string DemoPackageTemplateName = "Wellness 5-Visit Care Pack";
    public const string DemoOnlineMeetingLink = "https://meet.example.com/clinic-demo-telehealth";
    private const string SeedMarkerReason = "Annual physical checkup";
    private const string DemoOnlineVisitReason = "Online telehealth follow-up consultation";
    private const string DemoExtraCompletedReason1 = "Preventive wellness review";
    private const string DemoExtraCompletedReason2 = "Chronic care check-in";
    private const string DemoDependentFirstName = "Leo";
    private const string DemoDependentLastName = "Carter";

    public static async Task SeedAsync(IServiceProvider services)
    {
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>();
        var config = scope.ServiceProvider.GetRequiredService<IConfiguration>();
        var clock = scope.ServiceProvider.GetRequiredService<ClinicClock>();
        var logger = scope.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger("DemoDataSeeder");

        await SeedDemoPatientAccountAsync(db, userManager, config, logger);
        await SeedDemoDoctorAccountAsync(db, userManager, config, logger);
        await SeedDemoDoctorProfilesAsync(db);
        await SeedDemoDependentAsync(db, clock);
        await SeedDemoServicesAsync(db);
        await SeedDemoSchedulesLeavesAndHolidaysAsync(db, clock);
        await SeedDemoAppointmentsAsync(db, clock);
        await SeedDemoGroupSessionsAsync(db, clock);
        await SeedDemoFeedbackAsync(db, clock);
        await SeedDemoPackagesAsync(db, clock);
        await SeedDemoWaitlistAsync(db, clock);
    }

    public static async Task<DemoResetResult> ResetDemoDataAsync(
        IServiceProvider services,
        string resolvedConnectionString,
        string contentRootPath,
        CancellationToken cancellationToken = default)
    {
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var clock = scope.ServiceProvider.GetRequiredService<ClinicClock>();
        var logger = scope.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger("DemoDataSeeder");

        string? backupPath = null;
        if (db.Database.IsSqlite() &&
            DatabaseStartupService.TryGetDatabaseFilePath(resolvedConnectionString, contentRootPath, out var dbFilePath) &&
            File.Exists(dbFilePath))
        {
            backupPath = await DatabaseStartupService.BackupSqliteDatabaseAsync(
                dbFilePath,
                clock,
                label: "pre-reset",
                cancellationToken: cancellationToken);
            logger.LogInformation("Created pre-reset backup at {BackupPath}", backupPath);
        }

        // Clear demo scheduling, waitlist, and appointment data while preserving Identity accounts, doctors, patients, and services.
        await using (var tx = await db.Database.BeginTransactionAsync(cancellationToken))
        {
            db.FeedbackModerationLogs.RemoveRange(await db.FeedbackModerationLogs.ToListAsync(cancellationToken));
            db.AppointmentFeedbacks.RemoveRange(await db.AppointmentFeedbacks.ToListAsync(cancellationToken));
            db.WaitlistEntries.RemoveRange(await db.WaitlistEntries.ToListAsync(cancellationToken));
            db.AppointmentStatusHistories.RemoveRange(await db.AppointmentStatusHistories.ToListAsync(cancellationToken));
            db.Appointments.RemoveRange(await db.Appointments.ToListAsync(cancellationToken));
            db.PatientPackages.RemoveRange(await db.PatientPackages.ToListAsync(cancellationToken));
            db.GroupSessions.RemoveRange(await db.GroupSessions.ToListAsync(cancellationToken));
            db.DoctorSchedules.RemoveRange(await db.DoctorSchedules.ToListAsync(cancellationToken));
            db.DoctorLeaves.RemoveRange(await db.DoctorLeaves.ToListAsync(cancellationToken));
            db.ClinicHolidays.RemoveRange(await db.ClinicHolidays.ToListAsync(cancellationToken));

            // Re-activate base doctors and base services so demo flows work out of the box.
            var baseDoctors = await db.Doctors.Where(d => d.Id >= 1 && d.Id <= 3).ToListAsync(cancellationToken);
            foreach (var doc in baseDoctors)
            {
                doc.IsActive = true;
            }

            var baseServices = await db.ClinicServices.Where(s => s.Id >= 1 && s.Id <= 4).ToListAsync(cancellationToken);
            foreach (var svc in baseServices)
            {
                svc.IsActive = true;
            }

            var demoServiceNames = new[] { DemoOnlineServiceName, DemoGroupServiceName, DemoStaffOnlyServiceName };
            var extraServices = await db.ClinicServices
                .Where(s => demoServiceNames.Contains(s.Name))
                .ToListAsync(cancellationToken);
            foreach (var svc in extraServices)
            {
                svc.IsActive = true;
            }

            var demoTemplates = await db.PackageTemplates
                .Where(t => t.Name == DemoPackageTemplateName)
                .ToListAsync(cancellationToken);
            foreach (var tpl in demoTemplates)
            {
                tpl.IsActive = true;
            }

            await db.SaveChangesAsync(cancellationToken);
            await tx.CommitAsync(cancellationToken);
        }

        await IdentitySeeder.SeedAsync(services);
        await SeedAsync(services);

        using var verifyScope = services.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<AppDbContext>();
        return new DemoResetResult(
            backupPath,
            await verifyDb.DoctorSchedules.CountAsync(cancellationToken),
            await verifyDb.DoctorLeaves.CountAsync(cancellationToken),
            await verifyDb.ClinicHolidays.CountAsync(cancellationToken),
            await verifyDb.Appointments.CountAsync(cancellationToken),
            await verifyDb.Patients.CountAsync(p => p.GuardianUserId != null, cancellationToken),
            await verifyDb.WaitlistEntries.CountAsync(cancellationToken),
            await verifyDb.GroupSessions.CountAsync(cancellationToken),
            await verifyDb.AppointmentFeedbacks.CountAsync(cancellationToken),
            await verifyDb.PatientPackages.CountAsync(cancellationToken));
    }

    private static async Task SeedDemoPatientAccountAsync(
        AppDbContext db,
        UserManager<IdentityUser> userManager,
        IConfiguration config,
        ILogger logger)
    {
        var patient = await db.Patients.FirstOrDefaultAsync(
            p => p.Email.ToLower() == DemoPatientEmail);
        if (patient is null)
        {
            return;
        }

        var existingUser = await userManager.FindByEmailAsync(DemoPatientEmail);
        if (existingUser is not null)
        {
            if (!await userManager.IsInRoleAsync(existingUser, Roles.Patient))
            {
                await userManager.AddToRoleAsync(existingUser, Roles.Patient);
            }

            if (string.IsNullOrEmpty(patient.UserId) &&
                !await db.Patients.AnyAsync(p => p.UserId == existingUser.Id))
            {
                patient.UserId = existingUser.Id;
                await db.SaveChangesAsync();
            }

            return;
        }

        var password = config["SeedUsers:PatientPassword"];
        if (string.IsNullOrWhiteSpace(password))
        {
            logger.LogWarning(
                "Skipping demo Patient account ({Email}): user-secret 'SeedUsers:PatientPassword' is not set.",
                DemoPatientEmail);
            return;
        }

        var user = new IdentityUser
        {
            UserName = DemoPatientEmail,
            Email = DemoPatientEmail,
            EmailConfirmed = true,
            LockoutEnabled = true
        };

        var createResult = await userManager.CreateAsync(user, password);
        if (!createResult.Succeeded)
        {
            var errors = string.Join("; ", createResult.Errors.Select(e => e.Description));
            logger.LogWarning("Could not seed demo Patient account ({Email}): {Errors}", DemoPatientEmail, errors);
            return;
        }

        await userManager.AddToRoleAsync(user, Roles.Patient);
        if (string.IsNullOrEmpty(patient.UserId))
        {
            patient.UserId = user.Id;
            await db.SaveChangesAsync();
        }
    }

    private static async Task SeedDemoDoctorAccountAsync(
        AppDbContext db,
        UserManager<IdentityUser> userManager,
        IConfiguration config,
        ILogger logger)
    {
        var doctor = await db.Doctors.FirstOrDefaultAsync(
            d => d.Email.ToLower() == DemoDoctorEmail);
        if (doctor is null)
        {
            return;
        }

        var existingUser = await userManager.FindByEmailAsync(DemoDoctorEmail);
        if (existingUser is not null)
        {
            if (!await userManager.IsInRoleAsync(existingUser, Roles.Doctor))
            {
                await userManager.AddToRoleAsync(existingUser, Roles.Doctor);
            }

            if (string.IsNullOrEmpty(doctor.UserId) &&
                !await db.Doctors.AnyAsync(d => d.UserId == existingUser.Id))
            {
                doctor.UserId = existingUser.Id;
                await db.SaveChangesAsync();
            }

            return;
        }

        var password = config["SeedUsers:DoctorPassword"];
        if (string.IsNullOrWhiteSpace(password))
        {
            logger.LogWarning(
                "Skipping demo Doctor account ({Email}): user-secret 'SeedUsers:DoctorPassword' is not set.",
                DemoDoctorEmail);
            return;
        }

        var user = new IdentityUser
        {
            UserName = DemoDoctorEmail,
            Email = DemoDoctorEmail,
            EmailConfirmed = true,
            LockoutEnabled = true
        };

        var createResult = await userManager.CreateAsync(user, password);
        if (!createResult.Succeeded)
        {
            var errors = string.Join("; ", createResult.Errors.Select(e => e.Description));
            logger.LogWarning("Could not seed demo Doctor account ({Email}): {Errors}", DemoDoctorEmail, errors);
            return;
        }

        await userManager.AddToRoleAsync(user, Roles.Doctor);
        if (string.IsNullOrEmpty(doctor.UserId))
        {
            doctor.UserId = user.Id;
            await db.SaveChangesAsync();
        }
    }

    private static async Task SeedDemoDependentAsync(AppDbContext db, ClinicClock clock)
    {
        var guardianPatient = await db.Patients
            .AsNoTracking()
            .FirstOrDefaultAsync(p => p.Email.ToLower() == DemoPatientEmail && p.UserId != null);
        if (guardianPatient?.UserId is null)
        {
            return;
        }

        var exists = await db.Patients.AnyAsync(p =>
            p.GuardianUserId == guardianPatient.UserId &&
            p.FirstName == DemoDependentFirstName &&
            p.LastName == DemoDependentLastName);
        if (exists)
        {
            return;
        }

        db.Patients.Add(new Patient
        {
            FirstName = DemoDependentFirstName,
            LastName = DemoDependentLastName,
            Email = guardianPatient.Email,
            Phone = guardianPatient.Phone,
            DateOfBirth = new DateOnly(2018, 5, 10),
            UserId = null,
            GuardianUserId = guardianPatient.UserId,
            Relationship = "Child",
            CreatedAt = clock.UtcNow
        });
        await db.SaveChangesAsync();
    }

    private static async Task SeedDemoWaitlistAsync(AppDbContext db, ClinicClock clock)
    {
        if (await db.WaitlistEntries.AnyAsync())
        {
            return;
        }

        var hasPatient1 = await db.Patients.AsNoTracking().AnyAsync(p => p.Id == 1);
        var hasDoctor3 = await db.Doctors.AsNoTracking().AnyAsync(d => d.Id == 3 && d.IsActive);
        var serviceId = await db.ClinicServices
            .AsNoTracking()
            .Where(s => s.Name == "General Consultation" && s.IsActive)
            .Select(s => (int?)s.Id)
            .FirstOrDefaultAsync();

        if (!hasPatient1 || !hasDoctor3 || !serviceId.HasValue)
        {
            return;
        }

        var today = AdjustToClinicDay(clock.Today.ToDateTime(TimeOnly.MinValue), forward: true);
        var preferredDate = DateOnly.FromDateTime(NextClinicDay(today, 2));

        db.WaitlistEntries.Add(new WaitlistEntry
        {
            PatientId = 1,
            DoctorId = 3,
            ClinicServiceId = serviceId.Value,
            PreferredDate = preferredDate,
            Reason = "Dermatology follow-up if an earlier slot opens",
            Status = WaitlistStatus.Active,
            CreatedAtUtc = clock.UtcNow
        });
        await db.SaveChangesAsync();
    }

    private static async Task SeedDemoDoctorProfilesAsync(AppDbContext db)
    {
        var doctors = await db.Doctors
            .Where(d => d.Id >= 1 && d.Id <= 3)
            .ToListAsync();

        var changed = false;
        foreach (var doc in doctors)
        {
            if (!string.IsNullOrWhiteSpace(doc.Bio))
            {
                continue;
            }

            switch (doc.Id)
            {
                case 1:
                    doc.Bio = "Board-certified family medicine physician with 12 years of experience in preventive care, chronic disease management, and primary telehealth consultations for adults and families.";
                    doc.LanguagesSpoken = "English, Filipino";
                    doc.ConsultationFeePhp = 800.00m;
                    doc.AcceptingNewPatients = true;
                    changed = true;
                    break;
                case 2:
                    doc.Bio = "Pediatric specialist focused on newborn wellness, childhood immunizations, developmental milestones, and family-centered acute care.";
                    doc.LanguagesSpoken = "English, Filipino, Mandarin";
                    doc.ConsultationFeePhp = 950.00m;
                    doc.AcceptingNewPatients = true;
                    changed = true;
                    break;
                case 3:
                    doc.Bio = "Clinical dermatologist treating eczema, acne, skin allergies, and preventive mole screenings for teens and adults.";
                    doc.LanguagesSpoken = "English, Cebuano";
                    doc.ConsultationFeePhp = 1200.00m;
                    doc.AcceptingNewPatients = true;
                    changed = true;
                    break;
            }
        }

        if (changed)
        {
            await db.SaveChangesAsync();
        }
    }

    private static async Task SeedDemoServicesAsync(AppDbContext db)
    {
        if (!await db.ClinicServices.AnyAsync())
        {
            db.ClinicServices.AddRange(
                new ClinicService { Name = "General Consultation", DurationMinutes = 30, IsActive = true },
                new ClinicService { Name = "Follow-up Visit", DurationMinutes = 15, IsActive = true },
                new ClinicService { Name = "Physical Examination", DurationMinutes = 45, IsActive = true },
                new ClinicService { Name = "Specialist Consultation", DurationMinutes = 60, IsActive = true });
            await db.SaveChangesAsync();
        }

        var services = await db.ClinicServices
            .Include(s => s.ServiceDoctors)
            .ToListAsync();

        var changed = false;

        // Configure distinct demo booking rules on base services 2-4 if still at default values.
        var followUp = services.FirstOrDefault(s => s.Name == "Follow-up Visit");
        if (followUp is not null &&
            followUp.Audience == ServiceAudience.Anyone &&
            followUp.ApprovalMode == ServiceApprovalMode.StaffApproval)
        {
            followUp.Audience = ServiceAudience.ReturningPatientsOnly;
            followUp.ApprovalMode = ServiceApprovalMode.AutoConfirm;
            changed = true;
        }

        var physical = services.FirstOrDefault(s => s.Name == "Physical Examination");
        if (physical is not null &&
            physical.MinimumNoticeMinutesOverride is null &&
            physical.MaxActiveBookingsPerPatient is null)
        {
            physical.MinimumNoticeMinutesOverride = 240;
            physical.MaxActiveBookingsPerPatient = 1;
            changed = true;
        }

        var specialist = services.FirstOrDefault(s => s.Name == "Specialist Consultation");
        if (specialist is not null && specialist.ServiceDoctors.Count == 0)
        {
            var specialistDoctorIds = await db.Doctors
                .AsNoTracking()
                .Where(d => d.Id == 2 || d.Id == 3)
                .Select(d => d.Id)
                .ToListAsync();
            foreach (var docId in specialistDoctorIds)
            {
                specialist.ServiceDoctors.Add(new ClinicServiceDoctor
                {
                    ClinicServiceId = specialist.Id,
                    DoctorId = docId
                });
                changed = true;
            }
        }

        if (!services.Any(s => s.Name == DemoOnlineServiceName))
        {
            db.ClinicServices.Add(new ClinicService
            {
                Name = DemoOnlineServiceName,
                DurationMinutes = 30,
                IsActive = true,
                Mode = ServiceMode.Online,
                Audience = ServiceAudience.Anyone,
                ApprovalMode = ServiceApprovalMode.AutoConfirm,
                AllowPatientSelfBooking = true
            });
            changed = true;
        }

        if (!services.Any(s => s.Name == DemoGroupServiceName))
        {
            db.ClinicServices.Add(new ClinicService
            {
                Name = DemoGroupServiceName,
                DurationMinutes = 60,
                IsActive = true,
                Mode = ServiceMode.InPerson,
                IsGroupService = true,
                Audience = ServiceAudience.Anyone,
                ApprovalMode = ServiceApprovalMode.AutoConfirm,
                AllowPatientSelfBooking = true
            });
            changed = true;
        }

        if (!services.Any(s => s.Name == DemoStaffOnlyServiceName))
        {
            db.ClinicServices.Add(new ClinicService
            {
                Name = DemoStaffOnlyServiceName,
                DurationMinutes = 30,
                IsActive = true,
                Mode = ServiceMode.InPerson,
                Audience = ServiceAudience.Anyone,
                ApprovalMode = ServiceApprovalMode.StaffApproval,
                AllowPatientSelfBooking = false
            });
            changed = true;
        }

        if (changed)
        {
            await db.SaveChangesAsync();
        }
    }

    private static async Task SeedDemoSchedulesLeavesAndHolidaysAsync(AppDbContext db, ClinicClock clock)
    {
        var doctorIds = await db.Doctors.AsNoTracking().Select(d => d.Id).ToHashSetAsync();
        var existingScheduleDoctorIds = await db.DoctorSchedules
            .AsNoTracking()
            .Select(s => s.DoctorId)
            .Distinct()
            .ToHashSetAsync();

        var addedSchedules = false;

        // Dr. Clara Reyes (Id 1): Mon-Fri 08:00-17:00 (break 12:00-13:00), Sat 08:00-15:00 (no break)
        if (doctorIds.Contains(1) && !existingScheduleDoctorIds.Contains(1))
        {
            foreach (var day in ScheduleService.ClinicDays)
            {
                var isSat = day == DayOfWeek.Saturday;
                db.DoctorSchedules.Add(new DoctorSchedule
                {
                    DoctorId = 1,
                    DayOfWeek = day,
                    IsWorkingDay = true,
                    StartTime = new TimeOnly(8, 0),
                    EndTime = isSat ? new TimeOnly(15, 0) : new TimeOnly(17, 0),
                    BreakStartTime = isSat ? null : new TimeOnly(12, 0),
                    BreakEndTime = isSat ? null : new TimeOnly(13, 0)
                });
            }
            addedSchedules = true;
        }

        // Dr. Marcus Chen (Id 2): Mon-Sat 09:00-16:00 (break 12:00-13:00)
        if (doctorIds.Contains(2) && !existingScheduleDoctorIds.Contains(2))
        {
            foreach (var day in ScheduleService.ClinicDays)
            {
                db.DoctorSchedules.Add(new DoctorSchedule
                {
                    DoctorId = 2,
                    DayOfWeek = day,
                    IsWorkingDay = true,
                    StartTime = new TimeOnly(9, 0),
                    EndTime = new TimeOnly(16, 0),
                    BreakStartTime = new TimeOnly(12, 0),
                    BreakEndTime = new TimeOnly(13, 0)
                });
            }
            addedSchedules = true;
        }

        // Dr. Hannah Patel (Id 3): Mon-Fri 09:00-17:00 (break 12:30-13:30), Sat 09:00-15:00 (no break)
        if (doctorIds.Contains(3) && !existingScheduleDoctorIds.Contains(3))
        {
            foreach (var day in ScheduleService.ClinicDays)
            {
                var isSat = day == DayOfWeek.Saturday;
                db.DoctorSchedules.Add(new DoctorSchedule
                {
                    DoctorId = 3,
                    DayOfWeek = day,
                    IsWorkingDay = true,
                    StartTime = new TimeOnly(9, 0),
                    EndTime = isSat ? new TimeOnly(15, 0) : new TimeOnly(17, 0),
                    BreakStartTime = isSat ? null : new TimeOnly(12, 30),
                    BreakEndTime = isSat ? null : new TimeOnly(13, 30)
                });
            }
            addedSchedules = true;
        }

        if (addedSchedules)
        {
            await db.SaveChangesAsync();
        }

        var todayDate = clock.Today;
        var createdAt = clock.UtcNow;

        if (doctorIds.Contains(2) && !await db.DoctorLeaves.AnyAsync())
        {
            var leaveStart = AdjustToClinicDate(todayDate.AddDays(10), forward: true);
            db.DoctorLeaves.Add(new DoctorLeave
            {
                DoctorId = 2,
                StartDate = leaveStart,
                EndDate = leaveStart,
                Reason = "Pediatrics continuing education seminar",
                CreatedAt = createdAt
            });
            await db.SaveChangesAsync();
        }

        if (!await db.ClinicHolidays.AnyAsync())
        {
            var holidayDate = AdjustToClinicDate(todayDate.AddDays(21), forward: true);
            db.ClinicHolidays.Add(new ClinicHoliday
            {
                Date = holidayDate,
                Name = "Clinic Annual Staff Day",
                CreatedAt = createdAt
            });
            await db.SaveChangesAsync();
        }
    }

    private static async Task SeedDemoAppointmentsAsync(AppDbContext db, ClinicClock clock)
    {
        var patientIds = await db.Patients.AsNoTracking().Select(p => p.Id).ToHashSetAsync();
        var doctorIds = await db.Doctors.AsNoTracking().Select(d => d.Id).ToHashSetAsync();
        if (!patientIds.IsSupersetOf([1, 2, 3, 4, 5]) || !doctorIds.IsSupersetOf([1, 2, 3]))
        {
            return;
        }

        var services = await db.ClinicServices.AsNoTracking().ToListAsync();
        int? svcGeneral = services.FirstOrDefault(s => s.Name == "General Consultation")?.Id;
        int? svcFollowUp = services.FirstOrDefault(s => s.Name == "Follow-up Visit")?.Id;
        int? svcPhysical = services.FirstOrDefault(s => s.Name == "Physical Examination")?.Id;
        int? svcOnline = services.FirstOrDefault(s => s.Name == DemoOnlineServiceName)?.Id;

        var today = AdjustToClinicDay(clock.Today.ToDateTime(TimeOnly.MinValue), forward: true);
        var todayDate = DateOnly.FromDateTime(today);
        var nextDay1 = NextClinicDay(today, 1);
        var nextDay2 = NextClinicDay(today, 2);
        var prevDay1 = PrevClinicDay(today, 1);
        var prevDay2 = PrevClinicDay(today, 2);
        var prevDay3 = PrevClinicDay(today, 3);
        var prevDay4 = PrevClinicDay(today, 4);
        var prevDay5 = PrevClinicDay(today, 5);
        var createdAt = clock.UtcNow;

        // Seed base 11 demo appointments once (keeps 6 appointments on today).
        if (!await db.Appointments.AnyAsync(a => a.Reason == SeedMarkerReason))
        {
            var completedToday = BuildSeedAppointment(2, 2, svcGeneral, today.AddHours(10), 30, "Pediatric wellness follow-up", AppointmentStatus.Completed, createdAt,
                ("Booked", null, AppointmentStatus.Confirmed, $"{IdentitySeeder.DemoStaffEmail} (Staff)", "Booked by clinic staff."),
                ("Checked In", AppointmentStatus.Confirmed, AppointmentStatus.Arrived, $"{IdentitySeeder.DemoStaffEmail} (Staff)", "Checked in (Queue #1)."),
                ("Consultation Started", AppointmentStatus.Arrived, AppointmentStatus.InConsultation, "Dr. Marcus Chen (Doctor)", "Consultation started (Queue #1)."),
                ("Completed", AppointmentStatus.InConsultation, AppointmentStatus.Completed, "Dr. Marcus Chen (Doctor)", "Visit completed."));
            completedToday.QueueDate = todayDate;
            completedToday.QueueNumber = 1;
            completedToday.ArrivedAtUtc = createdAt.AddMinutes(-55);
            completedToday.ConsultationStartedAtUtc = createdAt.AddMinutes(-43); // 12 min wait
            completedToday.CompletedAtUtc = createdAt.AddMinutes(-20);

            var completedPrev = BuildSeedAppointment(1, 1, svcGeneral, prevDay2.AddHours(10).AddMinutes(30), 30, "Routine lab results review", AppointmentStatus.Completed, createdAt,
                ("Booked", null, AppointmentStatus.Confirmed, $"{IdentitySeeder.DemoStaffEmail} (Staff)", "Booked by clinic staff."),
                ("Checked In", AppointmentStatus.Confirmed, AppointmentStatus.Arrived, $"{IdentitySeeder.DemoStaffEmail} (Staff)", "Checked in (Queue #1)."),
                ("Consultation Started", AppointmentStatus.Arrived, AppointmentStatus.InConsultation, $"{DemoDoctorEmail} (Doctor)", "Consultation started (Queue #1)."),
                ("Completed", AppointmentStatus.InConsultation, AppointmentStatus.Completed, $"{DemoDoctorEmail} (Doctor)", "Visit completed."));
            completedPrev.QueueDate = DateOnly.FromDateTime(prevDay2);
            completedPrev.QueueNumber = 1;
            completedPrev.ArrivedAtUtc = createdAt.AddDays(-2).AddMinutes(-30);
            completedPrev.ConsultationStartedAtUtc = createdAt.AddDays(-2).AddMinutes(-12); // 18 min wait
            completedPrev.CompletedAtUtc = createdAt.AddDays(-2);

            var doc1InConsult = BuildSeedAppointment(4, 1, svcGeneral, today.AddHours(9).AddMinutes(30), 30, "Follow-up blood pressure check", AppointmentStatus.InConsultation, createdAt,
                ("Booked", null, AppointmentStatus.Confirmed, $"{IdentitySeeder.DemoStaffEmail} (Staff)", "Confirmed by clinic staff."),
                ("Checked In", AppointmentStatus.Confirmed, AppointmentStatus.Arrived, $"{IdentitySeeder.DemoStaffEmail} (Staff)", "Checked in (Queue #1)."),
                ("Consultation Started", AppointmentStatus.Arrived, AppointmentStatus.InConsultation, $"{DemoDoctorEmail} (Doctor)", "Consultation started (Queue #1)."));
            doc1InConsult.QueueDate = todayDate;
            doc1InConsult.QueueNumber = 1;
            doc1InConsult.ArrivedAtUtc = createdAt.AddMinutes(-24);
            doc1InConsult.ConsultationStartedAtUtc = createdAt.AddMinutes(-10); // 14 min wait

            var doc1Arrived = BuildSeedAppointment(5, 1, svcFollowUp, today.AddHours(10), 15, "Prescription renewal review", AppointmentStatus.Arrived, createdAt,
                ("Booked", null, AppointmentStatus.Confirmed, $"{IdentitySeeder.DemoStaffEmail} (Staff)", "Confirmed by clinic staff."),
                ("Checked In", AppointmentStatus.Confirmed, AppointmentStatus.Arrived, $"{IdentitySeeder.DemoStaffEmail} (Staff)", "Checked in (Queue #2)."));
            doc1Arrived.QueueDate = todayDate;
            doc1Arrived.QueueNumber = 2;
            doc1Arrived.ArrivedAtUtc = createdAt.AddMinutes(-11);

            var doc2Arrived = BuildSeedAppointment(3, 2, svcGeneral, today.AddHours(10).AddMinutes(30), 30, "Child fever evaluation", AppointmentStatus.Arrived, createdAt,
                ("Booked", null, AppointmentStatus.Confirmed, $"{IdentitySeeder.DemoStaffEmail} (Staff)", "Confirmed by clinic staff."),
                ("Checked In", AppointmentStatus.Confirmed, AppointmentStatus.Arrived, $"{IdentitySeeder.DemoStaffEmail} (Staff)", "Checked in (Queue #2)."));
            doc2Arrived.QueueDate = todayDate;
            doc2Arrived.QueueNumber = 2;
            doc2Arrived.ArrivedAtUtc = createdAt.AddMinutes(-7);

            var candidates = new List<Appointment>
            {
                BuildSeedAppointment(1, 1, svcGeneral, today.AddHours(9), 30, SeedMarkerReason, AppointmentStatus.Confirmed, createdAt,
                    ("Requested", null, AppointmentStatus.Pending, $"{DemoPatientEmail} (Patient)", "Booking request submitted."),
                    ("Confirmed", AppointmentStatus.Pending, AppointmentStatus.Confirmed, $"{IdentitySeeder.DemoStaffEmail} (Staff)", "Confirmed by clinic staff.")),
                doc1InConsult,
                doc1Arrived,
                completedToday,
                doc2Arrived,
                BuildSeedAppointment(3, 3, svcPhysical, today.AddHours(11), 45, "Dermatology rash consultation", AppointmentStatus.Pending, createdAt,
                    ("Requested", null, AppointmentStatus.Pending, "noah.kim@example.com (Patient)", "Awaiting clinic confirmation.")),
                BuildSeedAppointment(1, 3, svcGeneral, nextDay1.AddHours(10), 30, "Skin screening follow-up", AppointmentStatus.Pending, createdAt,
                    ("Requested", null, AppointmentStatus.Pending, $"{DemoPatientEmail} (Patient)", "Awaiting clinic confirmation.")),
                BuildSeedAppointment(4, 1, svcGeneral, nextDay2.AddHours(10).AddMinutes(30), 30, "Blood pressure review", AppointmentStatus.Confirmed, createdAt,
                    ("Booked", null, AppointmentStatus.Confirmed, $"{IdentitySeeder.DemoStaffEmail} (Staff)", "Confirmed by clinic staff.")),
                completedPrev,
                BuildSeedAppointment(1, 2, svcGeneral, prevDay5.AddHours(14), 30, "Flu shot consultation", AppointmentStatus.Cancelled, createdAt,
                    ("Requested", null, AppointmentStatus.Pending, $"{DemoPatientEmail} (Patient)", "Booking request submitted."),
                    ("Cancelled", AppointmentStatus.Pending, AppointmentStatus.Cancelled, $"{DemoPatientEmail} (Patient)", "Cancelled by patient.")),
                BuildSeedAppointment(5, 1, svcFollowUp, prevDay1.AddHours(13).AddMinutes(30), 15, "Medication refill consult", AppointmentStatus.NoShow, createdAt,
                    ("Booked", null, AppointmentStatus.Confirmed, $"{IdentitySeeder.DemoStaffEmail} (Staff)", "Booked by clinic staff."),
                    ("No-Show", AppointmentStatus.Confirmed, AppointmentStatus.NoShow, $"{IdentitySeeder.DemoStaffEmail} (Staff)", "Patient did not attend."))
            };

            var existing = await db.Appointments
                .AsNoTracking()
                .Where(a => a.Status != AppointmentStatus.Cancelled)
                .Select(a => new { a.DoctorId, a.PatientId, a.StartTime, a.EndTime })
                .ToListAsync();

            foreach (var appt in candidates)
            {
                var collides = existing.Any(e =>
                    (e.DoctorId == appt.DoctorId || e.PatientId == appt.PatientId) &&
                    AvailabilityService.Overlaps(appt.StartTime, appt.EndTime, e.StartTime, e.EndTime));
                if (!collides)
                {
                    db.Appointments.Add(appt);
                }
            }

            await db.SaveChangesAsync();
        }

        // Seed V7 demo appointments (2 extra completed visits for ratings + 1 online visit with link), idempotently.
        var v7Candidates = new List<Appointment>();

        if (!await db.Appointments.AnyAsync(a => a.Reason == DemoExtraCompletedReason1))
        {
            var extra1 = BuildSeedAppointment(2, 1, svcGeneral, prevDay3.AddHours(11), 30, DemoExtraCompletedReason1, AppointmentStatus.Completed, createdAt.AddDays(-3),
                ("Booked", null, AppointmentStatus.Confirmed, $"{IdentitySeeder.DemoStaffEmail} (Staff)", "Booked by clinic staff."),
                ("Completed", AppointmentStatus.InConsultation, AppointmentStatus.Completed, $"{DemoDoctorEmail} (Doctor)", "Visit completed."));
            extra1.CompletedAtUtc = createdAt.AddDays(-3);
            v7Candidates.Add(extra1);
        }

        if (!await db.Appointments.AnyAsync(a => a.Reason == DemoExtraCompletedReason2))
        {
            var extra2 = BuildSeedAppointment(4, 1, svcGeneral, prevDay4.AddHours(11), 30, DemoExtraCompletedReason2, AppointmentStatus.Completed, createdAt.AddDays(-4),
                ("Booked", null, AppointmentStatus.Confirmed, $"{IdentitySeeder.DemoStaffEmail} (Staff)", "Booked by clinic staff."),
                ("Completed", AppointmentStatus.InConsultation, AppointmentStatus.Completed, $"{DemoDoctorEmail} (Doctor)", "Visit completed."));
            extra2.CompletedAtUtc = createdAt.AddDays(-4);
            v7Candidates.Add(extra2);
        }

        if (svcOnline.HasValue && !await db.Appointments.AnyAsync(a => a.Reason == DemoOnlineVisitReason))
        {
            var onlineAppt = BuildSeedAppointment(1, 1, svcOnline, nextDay1.AddHours(14), 30, DemoOnlineVisitReason, AppointmentStatus.Confirmed, createdAt,
                ("Booked", null, AppointmentStatus.Confirmed, $"{DemoPatientEmail} (Patient)", "Auto-confirmed online telehealth visit."),
                ("Meeting Link Updated", AppointmentStatus.Confirmed, AppointmentStatus.Confirmed, $"{DemoDoctorEmail} (Doctor)", "Online meeting link added."));
            onlineAppt.IsOnline = true;
            onlineAppt.MeetingLink = DemoOnlineMeetingLink;
            v7Candidates.Add(onlineAppt);
        }

        if (v7Candidates.Count > 0)
        {
            var existingAll = await db.Appointments
                .AsNoTracking()
                .Where(a => a.Status != AppointmentStatus.Cancelled)
                .Select(a => new { a.DoctorId, a.PatientId, a.StartTime, a.EndTime })
                .ToListAsync();

            var addedAny = false;
            foreach (var appt in v7Candidates)
            {
                var collides = existingAll.Any(e =>
                    (e.DoctorId == appt.DoctorId || e.PatientId == appt.PatientId) &&
                    AvailabilityService.Overlaps(appt.StartTime, appt.EndTime, e.StartTime, e.EndTime));
                if (!collides)
                {
                    db.Appointments.Add(appt);
                    addedAny = true;
                }
            }

            if (addedAny)
            {
                await db.SaveChangesAsync();
            }
        }
    }

    private static async Task SeedDemoGroupSessionsAsync(AppDbContext db, ClinicClock clock)
    {
        if (await db.GroupSessions.AnyAsync())
        {
            return;
        }

        var groupService = await db.ClinicServices
            .AsNoTracking()
            .FirstOrDefaultAsync(s => s.Name == DemoGroupServiceName && s.IsGroupService && s.IsActive);
        var hasDoctor1 = await db.Doctors.AsNoTracking().AnyAsync(d => d.Id == 1 && d.IsActive);
        var patientIds = await db.Patients.AsNoTracking().Select(p => p.Id).ToHashSetAsync();

        if (groupService is null || !hasDoctor1 || !patientIds.IsSupersetOf([2, 4]))
        {
            return;
        }

        var today = AdjustToClinicDay(clock.Today.ToDateTime(TimeOnly.MinValue), forward: true);
        var sessionStart = NextClinicDay(today, 2).AddHours(14);
        var sessionEnd = sessionStart.AddMinutes(groupService.DurationMinutes);
        var nowUtc = clock.UtcNow;

        var session = new GroupSession
        {
            DoctorId = 1,
            ClinicServiceId = groupService.Id,
            StartTime = sessionStart,
            EndTime = sessionEnd,
            Capacity = 8,
            IsCancelled = false,
            CreatedAtUtc = nowUtc
        };
        db.GroupSessions.Add(session);
        await db.SaveChangesAsync();

        var seat1 = BuildSeedAppointment(2, 1, groupService.Id, sessionStart, groupService.DurationMinutes, "Diabetes & nutrition group seat", AppointmentStatus.Confirmed, nowUtc,
            ("Booked", null, AppointmentStatus.Confirmed, "maya.brooks@example.com (Patient)", "Group session seat confirmed."));
        seat1.GroupSessionId = session.Id;

        var seat2 = BuildSeedAppointment(4, 1, groupService.Id, sessionStart, groupService.DurationMinutes, "Diabetes & nutrition group seat", AppointmentStatus.Confirmed, nowUtc,
            ("Booked", null, AppointmentStatus.Confirmed, "sofia.morales@example.com (Patient)", "Group session seat confirmed."));
        seat2.GroupSessionId = session.Id;

        db.Appointments.AddRange(seat1, seat2);
        await db.SaveChangesAsync();
    }

    private static async Task SeedDemoFeedbackAsync(AppDbContext db, ClinicClock clock)
    {
        if (await db.AppointmentFeedbacks.AnyAsync())
        {
            return;
        }

        var completed = await db.Appointments
            .Where(a => a.Status == AppointmentStatus.Completed)
            .OrderBy(a => a.Id)
            .ToListAsync();

        if (completed.Count == 0)
        {
            return;
        }

        var nowUtc = clock.UtcNow;
        var doc1Comments = new (int Rating, string Comment)[]
        {
            (5, "Dr. Reyes listened carefully and explained my lab results in plain language."),
            (5, "Very thorough checkup, on time, and clear follow-up plan."),
            (4, "Friendly clinic staff and helpful guidance on managing blood pressure.")
        };

        var doc1Index = 0;
        var doc2Seeded = false;
        var added = false;

        foreach (var appt in completed)
        {
            if (!appt.CompletedAtUtc.HasValue)
            {
                appt.CompletedAtUtc = nowUtc.AddDays(-1);
            }

            if (appt.DoctorId == 1 && doc1Index < doc1Comments.Length)
            {
                var (rating, comment) = doc1Comments[doc1Index++];
                db.AppointmentFeedbacks.Add(new AppointmentFeedback
                {
                    AppointmentId = appt.Id,
                    DoctorId = appt.DoctorId,
                    PatientId = appt.PatientId,
                    SubmittedByUserId = "seed-demo",
                    Rating = rating,
                    Comment = comment,
                    CreatedAtUtc = appt.CompletedAtUtc.Value.AddHours(2)
                });
                added = true;
            }
            else if (appt.DoctorId == 2 && !doc2Seeded)
            {
                doc2Seeded = true;
                db.AppointmentFeedbacks.Add(new AppointmentFeedback
                {
                    AppointmentId = appt.Id,
                    DoctorId = appt.DoctorId,
                    PatientId = appt.PatientId,
                    SubmittedByUserId = "seed-demo",
                    Rating = 5,
                    Comment = "Great with kids and answered all our immunization questions.",
                    CreatedAtUtc = appt.CompletedAtUtc.Value.AddHours(1)
                });
                added = true;
            }
        }

        if (added)
        {
            await db.SaveChangesAsync();
        }
    }

    private static async Task SeedDemoPackagesAsync(AppDbContext db, ClinicClock clock)
    {
        var template = await db.PackageTemplates
            .Include(t => t.CoveredServices)
            .FirstOrDefaultAsync(t => t.Name == DemoPackageTemplateName);

        if (template is null)
        {
            var coveredServiceIds = await db.ClinicServices
                .AsNoTracking()
                .Where(s => s.Name == "General Consultation" || s.Name == "Follow-up Visit" || s.Name == DemoOnlineServiceName)
                .Select(s => s.Id)
                .ToListAsync();

            if (coveredServiceIds.Count == 0)
            {
                return;
            }

            template = new PackageTemplate
            {
                Name = DemoPackageTemplateName,
                TotalSessions = 5,
                ValidityDays = 90,
                IsActive = true
            };
            foreach (var sid in coveredServiceIds)
            {
                template.CoveredServices.Add(new PackageTemplateService { ClinicServiceId = sid });
            }

            db.PackageTemplates.Add(template);
            await db.SaveChangesAsync();
        }

        if (await db.PatientPackages.AnyAsync())
        {
            return;
        }

        var hasPatient1 = await db.Patients.AsNoTracking().AnyAsync(p => p.Id == 1);
        if (!hasPatient1)
        {
            return;
        }

        db.PatientPackages.Add(new PatientPackage
        {
            PackageTemplateId = template.Id,
            PatientId = 1,
            PackageName = template.Name,
            TotalSessions = template.TotalSessions,
            ReservedSessions = 0,
            ConsumedSessions = 2,
            AssignedDate = clock.Today.AddDays(-15),
            AssignedBy = $"{IdentitySeeder.DemoStaffEmail} (Staff)",
            AssignedAtUtc = clock.UtcNow.AddDays(-15),
            ExpiresOn = clock.Today.AddDays(75),
            IsCancelled = false
        });
        await db.SaveChangesAsync();
    }

    private static Appointment BuildSeedAppointment(
        int patientId,
        int doctorId,
        int? serviceId,
        DateTime startTime,
        int durationMinutes,
        string reason,
        AppointmentStatus status,
        DateTime createdAtUtc,
        params (string Action, AppointmentStatus? From, AppointmentStatus To, string By, string Notes)[] history)
    {
        var appt = new Appointment
        {
            BookingReference = AppointmentService.GenerateBookingReference(),
            PatientId = patientId,
            DoctorId = doctorId,
            ClinicServiceId = serviceId,
            StartTime = startTime,
            EndTime = startTime.AddMinutes(durationMinutes),
            Reason = reason,
            Status = status,
            CreatedAt = createdAtUtc
        };

        var offset = 0;
        foreach (var (action, from, to, by, notes) in history)
        {
            appt.StatusHistory.Add(new AppointmentStatusHistory
            {
                Action = action,
                FromStatus = from,
                ToStatus = to,
                ChangedBy = by,
                Notes = notes,
                ChangedAtUtc = createdAtUtc.AddSeconds(offset++)
            });
        }

        return appt;
    }

    private static DateOnly AdjustToClinicDate(DateOnly date, bool forward) =>
        date.DayOfWeek == DayOfWeek.Sunday ? date.AddDays(forward ? 1 : -1) : date;

    private static DateTime AdjustToClinicDay(DateTime date, bool forward) =>
        date.DayOfWeek == DayOfWeek.Sunday ? date.AddDays(forward ? 1 : -1) : date;

    private static DateTime NextClinicDay(DateTime start, int offset)
    {
        var current = start;
        for (var i = 0; i < offset; i++)
        {
            current = AdjustToClinicDay(current.AddDays(1), forward: true);
        }
        return current;
    }

    private static DateTime PrevClinicDay(DateTime start, int offset)
    {
        var current = start;
        for (var i = 0; i < offset; i++)
        {
            current = AdjustToClinicDay(current.AddDays(-1), forward: false);
        }
        return current;
    }
}
