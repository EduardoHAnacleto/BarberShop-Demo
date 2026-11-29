using BarberShop.Application.Common;
using BarberShop.Application.DTOs;
using BarberShop.Domain.Models;

namespace BarberShop.Application.Interfaces;

public interface IAppointmentsService
{
    Task<List<AppointmentResponseDTO>> GetAllAsync();
    Task<PagedResult<AppointmentResponseDTO>> GetAllAsync(PaginationParams pagination);
    Task<AppointmentResponseDTO?> GetByIdAsync(int id);

    Task<Result<AppointmentResponseDTO>> Create(AppointmentRequestDTO dto);
    Task<Result<RecurringAppointmentResultDTO>> CreateRecurring(RecurringAppointmentRequestDTO dto);
    /// <param name="isStaff">
    /// True for an admin or the booking's assigned worker, who may change
    /// anything on it. False — the booking's own customer — takes only the
    /// new time and the notes from the body; the stored status, customer,
    /// worker and service stand whatever it says. A customer may PUT their
    /// booking to reschedule it, not to mark it Completed or to move it onto
    /// another customer's record. The controller passes
    /// IAppointmentAccessService.CanChangeStatusAsync.
    /// </param>
    Task<Result<AppointmentResponseDTO>> Update(int id, AppointmentRequestDTO dto, bool isStaff);
    Task<Result<AppointmentResponseDTO>> ChangeStatus(int id, Status status);
    Task<Result<AppointmentResponseDTO>> Delete(int id);

    Task<List<AppointmentResponseDTO>> GetByDateRange(DateTime start, DateTime end);
    Task<List<AppointmentResponseDTO>> GetByWorker(int workerId);
    Task<List<AppointmentResponseDTO>> GetByCustomer(int customerId);
    Task<List<AppointmentResponseDTO>> GetByService(int serviceId);
    Task<List<AppointmentResponseDTO>> GetByStatus(Status status);

    Task<Result<List<AppointmentResponseDTO>>> DelayAppointments(List<int> idList, TimeSpan time);
    Task<Result<List<AppointmentResponseDTO>>> CancelAppointments(List<int> idList);
}
