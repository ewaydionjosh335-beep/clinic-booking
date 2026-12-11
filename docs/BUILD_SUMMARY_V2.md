# ClinicBooking V2 — Phases 9–13 Build Summary

Extended ClinicBooking (Phases 1–8) with ASP.NET Core Identity authentication, role-based authorization and data isolation, role-specific dashboards, mobile-responsive UI (360px/768px/desktop), and Development demo seeding. Fake data only; secrets kept in `dotnet user-secrets`.

## Phases & Commits

9. **Authentication** (`c85b3ff`)
   - Added `Microsoft.AspNetCore.Identity.EntityFrameworkCore` (`10.*`), `Roles` (`Admin`, `Staff`, `Patient`), `IdentitySeeder`, and `AccountService`.
   - Inherited `IdentityDbContext<IdentityUser>` in `AppDbContext`, added nullable unique `Patient.UserId` (`SetNull` FK), and applied new migration `AddIdentityAndPatientUserId` to `clinic.db` without rewriting prior migrations.
   - Added Login (5-attempt lockout), Logout, Register (creates linked `Patient`; blocks auto-linking existing patient emails with clinic-contact message), AccessDenied, and Staff/Admin `Patients/LinkAccount`.
   - Seeded 3 roles plus demo Admin (`admin@clinic.example`) and Staff (`staff@clinic.example`) from `SeedUsers:*` user-secrets (skips and warns if missing).
10. **Authorization** (`7622402`)
    - Enforced login by default (`AuthorizeFolder("/")`), allowing anonymous access only to Login, Register, AccessDenied, and Error.
    - Enforced roles on all page models and handlers (`Admin` for Doctor mutations; `Admin,Staff` for Patients/Doctors/Appointment edits; `Patient` scoped strictly to own linked profile and appointments).
    - Prevented URL/form ID tampering (never trusts posted `PatientId` or `Patient.Id`), blocked patients from completing visits, limited patient cancel/reschedule to future visits, and hid other patients' details in patient conflict messages.
    - Added 18 xUnit tests in `AuthorizationTests.cs`.
    - **Navbar fix** (`fa63224`): Hid authenticated app links (`Dashboard`, `Appointments`, `Patients`, `Doctors`) when signed out.
11. **Role-Based Experience** (`b1a0cfb`)
    - Added role-specific navbars (with role badge) and separate Admin, Staff, and Patient dashboards (Patient: Upcoming Appointments, Appointment History, Book Appointment, My Profile via `/Account/Profile`).
    - Added `StaffService` and Admin-only `/Staff` pages to create, deactivate (`LockoutEnd = DateTimeOffset.MaxValue` + security stamp refresh), and reactivate Staff accounts; Login distinguishes deactivated accounts from failed-attempt lockouts.
    - Upgraded `/Account/AccessDenied` with requested path, current user/role, Dashboard link, and Sign Out button.
12. **Mobile Responsive** (`64ecb2b`)
    - Designed for 360px first in `wwwroot/css/site.css` and `_Layout.cshtml`: `overflow-x: clip`, `>= 44px` tap targets, full-width mobile inputs/buttons, collapsible `navbar-expand-md`, sticky wrapping footer, and CSS stacked-card tables (`table.responsive-cards` with `data-label`) below 768px across all pages.
13. **Demo Polish** (`5457542`)
    - Added `DemoDataSeeder` (Development-only, seeded once, overlap-safe): seeds 8 realistic fake appointments across past/today/upcoming clinic days plus linked demo Patient account (`liam.carter@example.com` from `SeedUsers:PatientPassword`).
    - Updated `README.md` with roles table, setup, `dotnet user-secrets` commands, step-by-step demo walkthrough, and screenshot placeholders.

## Issues Hit & Fixed

- **Build file lock (`MSB3026`/`MSB3027`):** Running `ClinicBooking.exe` locked `bin\Debug\net10.0\ClinicBooking.exe`; stopped the process before building.
- **Email wildcard edge case:** Switched `AccountService` existing-patient email lookup from `EF.Functions.Like` to `p.Email.ToLower() == lowerEmail` so `_`/`%` cannot match as wildcards.
- **Dev static assets in headless test:** Running `ClinicBooking.exe` directly defaulted to `Production` and returned 0-byte static assets; launched test server with `ASPNETCORE_ENVIRONMENT=Development`.
- **768px navbar & table squeeze:** Admin email wrapped vertically into a `222px` navbar and `/Appointments` action buttons overflowed at 768px; hid email between `md` and `lg` (`d-md-none d-lg-inline`) and changed Actions cell to `text-lg-nowrap` (`<nav>` dropped to `57px`, table fit `696px`/`696px`).

## Testing Performed

- **Build:** `dotnet build ClinicBooking.csproj` — 0 warnings, 0 errors after every phase.
- **Automated xUnit suite:** `dotnet test tests/ClinicBooking.Tests/ClinicBooking.Tests.csproj` — **58/58 passed** (`ValidationTests`: 13, `AvailabilityTests`: 15, `AuthenticationTests`: 6, `AuthorizationTests`: 18, `RoleExperienceTests`: 6).
- **Browser responsive checks:** Verified `360x800` (13/13 pages/states: 0 overflow, `>= 44px` controls, stacked cards, hamburger toggle), `768x900` (`57px` single-row navbar, `0` overflow, visible `thead`, no table clipping), and `1280x900`.
- **Live end-to-end role checks (17/17 passed):** Verified Anonymous redirects/allowlist, Admin full access + seeded schedule, Staff read-only Doctors + AccessDenied on Admin routes, and Patient isolation, profile/edit access, tampered-`PatientId` defense, and private conflict messages.
