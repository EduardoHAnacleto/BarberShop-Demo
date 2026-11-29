using BarberShop.Domain.Models;
using BarberShop.Infrastructure.Data;

namespace BarberShop.API.Demo;

// Builds the Portfolio demo dataset: a small but believable shop with three
// barbers, a service menu, a month of history (completed visits, reviews,
// a few cancellations) and two weeks of upcoming bookings. Every date is
// relative to the shop's "now", so the demo always looks current no matter
// when it was last reset. A fixed random seed keeps the shape stable between
// resets.
public static class DemoDataSeeder
{
    private const int PastDays = 28;
    private const int FutureDays = 14;

    public static async Task SeedAsync(AppDbContext db, DateTime shopNow, CancellationToken ct = default)
    {
        var rng = new Random(20260701);
        var utcNow = DateTime.UtcNow;
        // Shop-local wall clock minus UTC — used to turn a shop-local
        // appointment end into the UTC instant stored in CompletedAt.
        var utcOffset = shopNow - utcNow;

        // ── Opening hours (same as database/schema.sql) ────────────────────
        var businessHours = new[]
        {
            Closed(DayOfWeek.Sunday),
            Open(DayOfWeek.Monday, "09:00", "18:00", "12:00", "13:00"),
            Open(DayOfWeek.Tuesday, "09:00", "18:00", "12:00", "13:00"),
            Open(DayOfWeek.Wednesday, "09:00", "18:00", "12:00", "13:00"),
            Open(DayOfWeek.Thursday, "09:00", "18:00", "12:00", "13:00"),
            Open(DayOfWeek.Friday, "09:00", "18:00", "12:00", "13:00"),
            Open(DayOfWeek.Saturday, "10:30", "16:00", null, null),
        };
        db.BusinessSchedules.AddRange(businessHours);

        // ── Service menu ───────────────────────────────────────────────────
        var haircut = NewService("Classic Haircut", "Scissor or clipper cut, wash and style.", 30, 35m);
        var fade = NewService("Skin Fade", "Tight skin fade blended into any length on top.", 45, 45m);
        var beard = NewService("Beard Trim & Shape", "Line-up, trim and hot towel finish.", 20, 25m);
        var combo = NewService("Haircut + Beard", "Full haircut plus beard trim and shape.", 60, 60m);
        var shave = NewService("Hot Towel Shave", "Traditional straight-razor shave with hot towels.", 30, 40m);
        var kids = NewService("Kids Cut (under 12)", "Quick, patient cuts for the little ones.", 25, 25m);
        db.Services.AddRange(haircut, fade, beard, combo, shave, kids);

        // ── Barbers ────────────────────────────────────────────────────────
        var carlos = NewWorker("Carlos Silva", DemoAccounts.Barber.Email, "Senior Barber", 32m,
            new DateTime(1990, 5, 15), "12 Queen Street, Auckland", "+64 21 555 0101",
            haircut, fade, beard, combo, shave);
        var mia = NewWorker("Mia Thompson", "mia@barbershop.com", "Barber", 28m,
            new DateTime(1996, 9, 2), "48 Ponsonby Road, Auckland", "+64 21 555 0102",
            haircut, fade, beard, combo, kids);
        var liam = NewWorker("Liam Walker", "liam@barbershop.com", "Apprentice Barber", 22m,
            new DateTime(2003, 1, 21), "7 Karangahape Road, Auckland", "+64 21 555 0103",
            haircut, beard, kids);
        var workers = new[] { carlos, mia, liam };
        db.Workers.AddRange(workers);

        // Per-worker overrides: Mia takes Saturdays off, Liam takes Mondays
        // off — exercises the worker-schedule feature in the admin UI.
        db.WorkerSchedules.AddRange(
            new WorkerSchedule { Worker = mia, DayOfWeek = DayOfWeek.Saturday, IsOpen = false },
            new WorkerSchedule { Worker = liam, DayOfWeek = DayOfWeek.Monday, IsOpen = false });

        // ── Customers ──────────────────────────────────────────────────────
        var jordan = NewCustomer("Jordan Lee", DemoAccounts.Client.Email, "+64 22 555 0201", new DateTime(1994, 3, 8));
        var customers = new List<Customer>
        {
            jordan,
            NewCustomer("Noah Brown", "noah.brown@example.com", "+64 22 555 0202", new DateTime(1988, 11, 30)),
            NewCustomer("Aria Patel", "aria.patel@example.com", "+64 22 555 0203", new DateTime(1999, 6, 14)),
            NewCustomer("Oliver Smith", "oliver.smith@example.com", "+64 22 555 0204", new DateTime(1985, 2, 2)),
            NewCustomer("Ethan Wilson", "ethan.wilson@example.com", "+64 22 555 0205", new DateTime(2001, 8, 19)),
            NewCustomer("Lucas Martin", "lucas.martin@example.com", "+64 22 555 0206", new DateTime(1979, 12, 5)),
            NewCustomer("Hemi Ngata", "hemi.ngata@example.com", "+64 22 555 0207", new DateTime(1992, 4, 27)),
            NewCustomer("Leo Chen", "leo.chen@example.com", "+64 22 555 0208", new DateTime(2012, 7, 9)),
        };
        db.Customers.AddRange(customers);

        // ── Demo logins (see DemoAccounts) ─────────────────────────────────
        db.Users.AddRange(
            NewUser(DemoAccounts.Admin),
            NewUser(DemoAccounts.Barber, worker: carlos),
            NewUser(DemoAccounts.Client, customer: jordan));

        // ── Appointments ───────────────────────────────────────────────────
        var appointments = new List<Appointment>();
        var takenByWorker = new HashSet<(Worker, DateTime)>();
        var takenByCustomer = new HashSet<(Customer, DateTime)>();

        // A weekly recurring booking (3 occurrences) shows the recurrence
        // feature: Noah, every week, same barber and time.
        var recurrenceId = Guid.NewGuid();
        var firstRecurring = NextWeekday(shopNow.Date.AddDays(1), DayOfWeek.Tuesday).Add(TimeSpan.Parse("09:00"));
        for (var week = 0; week < 3; week++)
        {
            var start = firstRecurring.AddDays(7 * week);
            var appointment = NewAppointment(carlos, customers[1], haircut, start, Status.Scheduled, utcNow);
            appointment.RecurrenceId = recurrenceId;
            appointment.ExtraDetails = "Weekly standing booking";
            Reserve(appointment);
        }

        for (var dayOffset = -PastDays; dayOffset <= FutureDays; dayOffset++)
        {
            var date = shopNow.Date.AddDays(dayOffset);
            var hours = businessHours.Single(b => b.DayOfWeek == date.DayOfWeek);
            if (!hours.IsOpen)
                continue;

            var slots = date.DayOfWeek == DayOfWeek.Saturday ? SaturdaySlots : WeekdaySlots;
            var isPast = dayOffset < 0;

            foreach (var worker in workers)
            {
                if (IsDayOff(worker, date.DayOfWeek, mia, liam))
                    continue;

                foreach (var slot in slots)
                {
                    var start = DateTime.SpecifyKind(date.Add(slot), DateTimeKind.Unspecified);
                    // Past days look busy, the next two weeks partly booked —
                    // leaving plenty of free slots for visitors to book.
                    var fill = isPast ? 0.6 : 0.3;
                    if (rng.NextDouble() > fill || takenByWorker.Contains((worker, start)))
                        continue;

                    var customer = PickCustomer(customers, start, rng);
                    if (customer is null)
                        continue;

                    var service = worker.ProvidedServices.ElementAt(rng.Next(worker.ProvidedServices.Count));
                    var end = start.AddMinutes(service.Duration);

                    Status status;
                    if (end <= shopNow)
                        status = rng.NextDouble() < 0.9 ? Status.Completed : Status.Cancelled;
                    else if (start <= shopNow.AddMinutes(30))
                        continue; // never seed a booking that is starting right now
                    else
                        status = Status.Scheduled;

                    var appointment = NewAppointment(worker, customer, service, start, status, utcNow);
                    if (status == Status.Completed)
                        appointment.CompletedAt = DateTime.SpecifyKind(end - utcOffset, DateTimeKind.Utc);
                    if (rng.NextDouble() < 0.15)
                        appointment.ExtraDetails = Notes[rng.Next(Notes.Length)];

                    Reserve(appointment);
                }
            }
        }

        // The demo client needs a visible history: give Jordan seven completed
        // visits (loyalty progress) and two upcoming bookings.
        AssignToDemoClient(appointments.Where(a => a.Status == Status.Completed), 7);
        AssignToDemoClient(appointments.Where(a => a.Status == Status.Scheduled && a.RecurrenceId is null), 2);

        db.Appointments.AddRange(appointments);

        // ── Reviews ────────────────────────────────────────────────────────
        // Jordan's two most recent visits stay unreviewed so the "leave a
        // review" flow has something to act on.
        var unreviewedForJordan = appointments
            .Where(a => a.Customer == jordan && a.Status == Status.Completed)
            .OrderByDescending(a => a.ScheduledFor)
            .Take(2)
            .ToHashSet();

        foreach (var appointment in appointments.Where(a => a.Status == Status.Completed))
        {
            if (unreviewedForJordan.Contains(appointment) || rng.NextDouble() > 0.55)
                continue;

            db.Reviews.Add(new Review
            {
                Appointment = appointment,
                Customer = appointment.Customer,
                Worker = appointment.Worker,
                Rating = Ratings[rng.Next(Ratings.Length)],
                Comment = ReviewComments[rng.Next(ReviewComments.Length)],
                CreatedAt = Min(utcNow, appointment.CompletedAt!.Value.AddHours(rng.Next(2, 30))),
            });
        }

        // ── Waitlist ───────────────────────────────────────────────────────
        var nextOpenDay = NextWeekday(shopNow.Date.AddDays(2), DayOfWeek.Friday);
        db.Waitlist.AddRange(
            new Waitlist
            {
                Customer = customers[2], Worker = carlos, Service = fade,
                PreferredDate = DateTime.SpecifyKind(nextOpenDay, DateTimeKind.Unspecified),
                CreatedAt = utcNow.AddHours(-20),
            },
            new Waitlist
            {
                Customer = customers[4], Worker = mia, Service = combo,
                PreferredDate = DateTime.SpecifyKind(nextOpenDay.AddDays(1), DateTimeKind.Unspecified),
                CreatedAt = utcNow.AddHours(-3),
            });

        await db.SaveChangesAsync(ct);

        void Reserve(Appointment appointment)
        {
            appointments.Add(appointment);
            takenByWorker.Add((appointment.Worker, appointment.ScheduledFor));
            takenByCustomer.Add((appointment.Customer, appointment.ScheduledFor));
        }

        Customer? PickCustomer(List<Customer> pool, DateTime start, Random random)
        {
            // Jordan (index 0) is assigned deliberately below; everyone else
            // is drawn at random, never double-booked at the same time.
            for (var attempt = 0; attempt < 5; attempt++)
            {
                var candidate = pool[random.Next(1, pool.Count)];
                if (!takenByCustomer.Contains((candidate, start)))
                    return candidate;
            }
            return null;
        }

        void AssignToDemoClient(IEnumerable<Appointment> source, int count)
        {
            var candidates = source
                .Where(a => !takenByCustomer.Contains((jordan, a.ScheduledFor)))
                .OrderBy(a => a.ScheduledFor)
                .ToList();
            if (candidates.Count == 0)
                return;

            var step = Math.Max(1, candidates.Count / count);
            foreach (var appointment in candidates.Where((_, i) => i % step == 0).Take(count))
            {
                takenByCustomer.Remove((appointment.Customer, appointment.ScheduledFor));
                appointment.Customer = jordan;
                takenByCustomer.Add((jordan, appointment.ScheduledFor));
            }
        }
    }

    private static readonly TimeSpan[] WeekdaySlots =
        new[] { "09:00", "10:00", "11:00", "13:30", "14:30", "15:30", "16:30" }
            .Select(TimeSpan.Parse).ToArray();

    private static readonly TimeSpan[] SaturdaySlots =
        new[] { "10:30", "11:30", "13:00", "14:00", "15:00" }
            .Select(TimeSpan.Parse).ToArray();

    private static readonly int[] Ratings = [5, 5, 5, 5, 4, 4, 4, 3];

    private static readonly string[] ReviewComments =
    [
        "Best fade I've had in Auckland. Booking again!",
        "Quick, friendly and spot on with what I asked for.",
        "Great chat, great cut. Highly recommend.",
        "Really careful with the beard line-up — top job.",
        "Online booking was easy and they were right on time.",
        "Good cut, a little wait past my slot but worth it.",
        "My son actually sat still for once. Legends.",
        "Hot towel shave was next level.",
    ];

    private static readonly string[] Notes =
    [
        "Prefers scissors only on top",
        "Keep the length on top, tidy the sides",
        "Sensitive skin — no alcohol aftershave",
        "Running 5 min late, texted ahead",
    ];

    private static bool IsDayOff(Worker worker, DayOfWeek day, Worker mia, Worker liam)
        => (worker == mia && day == DayOfWeek.Saturday)
           || (worker == liam && day == DayOfWeek.Monday);

    private static DateTime NextWeekday(DateTime from, DayOfWeek day)
    {
        var date = from.Date;
        while (date.DayOfWeek != day)
            date = date.AddDays(1);
        return DateTime.SpecifyKind(date, DateTimeKind.Unspecified);
    }

    private static BusinessSchedule Closed(DayOfWeek day) => new() { DayOfWeek = day, IsOpen = false };

    private static BusinessSchedule Open(DayOfWeek day, string open, string close, string? breakStart, string? breakEnd)
        => new()
        {
            DayOfWeek = day,
            IsOpen = true,
            OpenTime = TimeSpan.Parse(open),
            CloseTime = TimeSpan.Parse(close),
            BreakStart = breakStart is null ? null : TimeSpan.Parse(breakStart),
            BreakEnd = breakEnd is null ? null : TimeSpan.Parse(breakEnd),
        };

    private static Service NewService(string name, string description, int minutes, decimal price)
        => new() { Name = name, Description = description, Duration = minutes, Price = price };

    private static Worker NewWorker(
        string name, string email, string position, decimal wage, DateTime birth,
        string address, string phone, params Service[] services)
        => new()
        {
            Name = name,
            Email = email,
            Position = position,
            WagePerHour = wage,
            DateOfBirth = birth,
            Address = address,
            PhoneNumber = phone,
            ProvidedServices = services.ToList(),
        };

    private static Customer NewCustomer(string name, string email, string phone, DateTime birth)
        => new() { Name = name, Email = email, PhoneNumber = phone, DateOfBirth = birth };

    private static User NewUser(DemoAccount account, Worker? worker = null, Customer? customer = null)
        => new()
        {
            Email = account.Email,
            PasswordHash = BCrypt.Net.BCrypt.HashPassword(account.Password),
            UserRole = account.Role,
            IsActive = true,
            Worker = worker,
            Customer = customer,
            SecurityStamp = StableSecurityStamp(account.Email),
        };

    // Demo accounts get the same security stamp on every seed, so with a
    // stable Jwt__Key their sessions survive a scheduled reset or a container
    // restart (ids are stable too — the seed order is fixed). The stamp is a
    // revocation marker, not a secret: forging a token still needs the key.
    // Accounts visitors register keep random stamps and vanish on reset.
    private static string StableSecurityStamp(string email)
        => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                System.Text.Encoding.UTF8.GetBytes("barbershop-demo-stamp:" + email)))
            [..32].ToLowerInvariant();

    private static Appointment NewAppointment(
        Worker worker, Customer customer, Service service, DateTime start, Status status, DateTime utcNow)
        => new()
        {
            Worker = worker,
            Customer = customer,
            Service = service,
            // The price snapshot the API takes when a booking is made; revenue
            // figures are summed from it, not from today's Service.Price.
            ServicePrice = service.Price,
            ScheduledFor = DateTime.SpecifyKind(start, DateTimeKind.Unspecified),
            Status = status,
            // Booked a few days ahead of time, never in the future.
            CreatedAt = Min(utcNow, DateTime.SpecifyKind(start.AddDays(-3), DateTimeKind.Utc)),
            LastUpdatedAt = null,
        };

    private static DateTime Min(DateTime a, DateTime b) => a < b ? a : b;
}
