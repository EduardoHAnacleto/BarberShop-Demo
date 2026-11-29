using BarberShop.Application.Interfaces;
using BarberShop.Domain.Models;
using BarberShop.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace BarberShop.Infrastructure.Repositories;

public class AppointmentRepository : GenericRepository<Appointment>, IAppointmentRepository
{
    public AppointmentRepository(AppDbContext context) : base(context)
    {
    }

    public async Task<List<Appointment>?> GetByDateRange(DateTime? dateStart, DateTime? dateEnd)
    {
        var appointments = await _context.Appointments
            .Include(p => p.Customer)
            .Include(p => p.Worker)
            .Include(p => p.Service)
            .Where(a => a.ScheduledFor >= dateStart && a.ScheduledFor <= dateEnd)
            .OrderByDescending(a => a.ScheduledFor).ToListAsync();
        return appointments;
    }

    public async Task<List<Appointment>?> GetByWorker(int workerId)
    {
        var appointments = await _context.Appointments
            .Include(p => p.Customer)
            .Include(p => p.Worker)
            .Include(p => p.Service)
            .Where(a => a.Worker.Id == workerId)
            .OrderByDescending(a => a.ScheduledFor).ToListAsync();
        return appointments;
    }

    public async Task<List<Appointment>?> GetByCustomer(int customerId)
    {
        var appointments = await _context.Appointments
            .Include(p => p.Customer)
            .Include(p => p.Worker)
            .Include(p => p.Service)
            .Where(a => a.Customer.Id == customerId)
            .OrderByDescending(a => a.ScheduledFor).ToListAsync();
        return appointments;
    }

    public async Task<List<Appointment>?> GetByService(int serviceId)
    {
        var appointments = await _context.Appointments
            .Include(p => p.Customer)
            .Include(p => p.Worker)
            .Include(p => p.Service)
            .Where(a => a.Service.Id == serviceId)
            .OrderByDescending(a => a.ScheduledFor).ToListAsync();
        return appointments;
    }

    public async Task<List<Appointment>?> GetByStatus(Status status)
    {
        var appointments = await _context.Appointments
            .Include(p => p.Customer)
            .Include(p => p.Worker)
            .Include(p => p.Service)
            .Where(a => a.Status == status)
            .OrderByDescending(a => a.ScheduledFor)
            .ToListAsync();
        return appointments;
    }

    // Through Update, not DbSet.Update, so that only the status and the date
    // are written: a delete saved from a copy read before someone moved the
    // booking must not move it back. See GenericRepository.Update.
    public Task VirtualDelete(Appointment obj)
    {
        obj.Status = Status.Deleted;
        obj.CompletedAt = DateTime.UtcNow;
        Update(obj);
        return Task.CompletedTask;
    }

    public Task<List<Appointment>> VirtualDeleteRange(List<Appointment> appointments)
    {
        foreach (var appointment in appointments)
        {
            appointment.Status = Status.Cancelled;
            appointment.CompletedAt = DateTime.UtcNow;
            Update(appointment);
        }
        return Task.FromResult(appointments);
    }
}
