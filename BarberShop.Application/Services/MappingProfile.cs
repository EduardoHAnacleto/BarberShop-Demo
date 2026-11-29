using AutoMapper;
using BarberShop.Application.DTOs;
using BarberShop.Domain.Models;

namespace BarberShop.Application.Services
{
    public class MappingProfile : Profile
    {
        public MappingProfile()
        {
            // Service
            CreateMap<Service, ServiceDTO>();
            // Id ignored for the same reason as User and Worker below: Update
            // maps the DTO onto an entity EF is already tracking, and the
            // client does not send an Id (the route carries it), so AutoMapper
            // wrote 0 over the primary key. EF then refused the whole save
            // with "The property 'Service.Id' is part of a key and so cannot
            // be modified", which the global handler reported as a bare 409 —
            // editing any service was impossible.
            CreateMap<ServiceDTO, Service>()
                .ForMember(dest => dest.Id, opt => opt.Ignore());

            // Customer
            CreateMap<Customer, CustomerDTO>();
            CreateMap<CustomerDTO, Customer>()
                .ForMember(dest => dest.Id, opt => opt.Ignore())
                // Only when the body named it, null included (see
                // CustomerDTO.DateOfBirth): the portal's profile save never
                // sends one, and wrote the DTO's default over the customer's.
                // A create that leaves it out keeps Customer's own default.
                .ForMember(dest => dest.DateOfBirth,
                    opt => opt.PreCondition(src => src.DateOfBirthGiven));

            // Worker
            CreateMap<Worker, WorkerDTO>();
            // Skip ProvidedServices on the inbound mapping; the service layer
            // re-attaches existing Service entities via _uow.Services.GetByIdAsync.
            // Without this Ignore, AutoMapper builds new Service instances with
            // explicit Ids and EF tries to INSERT them, hitting IDENTITY_INSERT.
            CreateMap<WorkerDTO, Worker>()
                .ForMember(dest => dest.Id, opt => opt.Ignore())
                .ForMember(dest => dest.ProvidedServices, opt => opt.Ignore())
                // Only when the body named it, null included (see
                // WorkerDTO.DateOfBirth). A create that leaves it out stores
                // none.
                .ForMember(dest => dest.DateOfBirth,
                    opt => opt.PreCondition(src => src.DateOfBirthGiven));

            // Appointment
            CreateMap<AppointmentRequestDTO, Appointment>()
                .ForMember(dest => dest.Id, opt => opt.Ignore())
                .ForMember(dest => dest.CompletedAt,
                    opt => opt.Ignore())
                // An omitted status keeps the booking's (see
                // AppointmentRequestDTO.Status) rather than writing the old
                // default, Scheduled, over a completed one.
                .ForMember(dest => dest.Status, opt =>
                {
                    opt.PreCondition(src => src.Status.HasValue);
                    opt.MapFrom(src => src.Status!.Value);
                })
                // Likewise omitted notes keep the booking's, and on a create
                // leave the new booking's empty default (see
                // AppointmentRequestDTO.ExtraDetails).
                .ForMember(dest => dest.ExtraDetails, opt =>
                {
                    opt.PreCondition(src => src.ExtraDetails != null);
                    opt.MapFrom(src => src.ExtraDetails!);
                });
            CreateMap<Appointment, AppointmentResponseDTO>()
                .ForMember(dest => dest.WorkerName,
                    opt => opt.MapFrom(src => src.Worker.Name))
                .ForMember(dest => dest.CustomerName,
                    opt => opt.MapFrom(src => src.Customer.Name))
                .ForMember(dest => dest.ServiceName,
                    opt => opt.MapFrom(src => src.Service.Name));

            // User
            CreateMap<User, UserRequestDTO>();
            CreateMap<UserRequestDTO, User>()
                // The route id is authoritative; mapping the DTO's Id (0 when
                // omitted by the client) onto a tracked entity would attempt
                // to modify the EF primary key.
                .ForMember(dest => dest.Id, opt => opt.Ignore())
                // Never overwrite the revocation stamp from client input.
                .ForMember(dest => dest.SecurityStamp, opt => opt.Ignore())
                // Nor when the account was made: the server records that, as
                // the user is first created (User.CreatedAt), and no request
                // may change it. Taking it from the body reset it to the time
                // of every edit.
                .ForMember(dest => dest.CreatedAt, opt => opt.Ignore())
                // Nor the lockout: sign-in sets it and the unlock endpoint
                // lifts it (see UserRequestDTO). Copied from the body, every
                // admin edit unlocked the account it saved.
                .ForMember(dest => dest.LockoutEnd, opt => opt.Ignore())
                // An omitted IsActive (null) leaves the account as it is,
                // rather than writing false over it — or true, as the DTO's
                // old default did, which reactivated a switched-off account
                // on any edit that left the field out. Create sets its own
                // default (see UsersService.Create).
                .ForMember(dest => dest.IsActive, opt =>
                {
                    opt.PreCondition(src => src.IsActive.HasValue);
                    opt.MapFrom(src => src.IsActive!.Value);
                })
                // The same for the role: omitted keeps it, where the old
                // plain enum wrote its default, Client, over an admin.
                .ForMember(dest => dest.UserRole, opt =>
                {
                    opt.PreCondition(src => src.UserRole.HasValue);
                    opt.MapFrom(src => src.UserRole!.Value);
                })
                .ForMember(dest => dest.PasswordHash, opt =>
                {
                    // The admin edit form sends an empty PasswordHash to mean
                    // "keep the current password" — hashing the empty string
                    // here would silently lock the user out of their account.
                    opt.PreCondition(src => !string.IsNullOrWhiteSpace(src.PasswordHash));
                    opt.MapFrom(src => BCrypt.Net.BCrypt.HashPassword(src.PasswordHash));
                });
            CreateMap<User, UserResponseDTO>(); 

            // BusinessSchedule
            // The inbound half of ReverseMap feeds the same in-place update as
            // Service and Customer above, so it needs the same key guard.
            CreateMap<BusinessSchedule, BusinessScheduleDTO>()
                .ReverseMap()
                .ForMember(dest => dest.Id, opt => opt.Ignore())
                // Nor the day, which is what the row is: there is one per
                // day of the week, under a unique index, and the route's id
                // names it. Mapped from the body, a PUT that left dayOfWeek
                // out turned the row into Sunday's (the enum's default), and
                // one naming another day moved the row onto that day — a 409
                // from the unique index, or, with that day's row gone, a week
                // with two Sundays and no Monday. The admin schedule page
                // sends each row's own day, so ignoring it changes nothing
                // there.
                .ForMember(dest => dest.DayOfWeek, opt => opt.Ignore());

            // WorkerSchedule
            CreateMap<WorkerSchedule, WorkerScheduleDTO>()
                .ReverseMap()
                .ForMember(dest => dest.Id, opt => opt.Ignore());

            // WorkingHours (Closure)
            CreateMap<ClosureDTO, WorkingHours>()
                .ForMember(dest => dest.Id, opt => opt.Ignore());

            // Review
            CreateMap<Review, ReviewResponseDTO>()
                .ForMember(dest => dest.CustomerName, opt => opt.MapFrom(src => src.Customer.Name))
                .ForMember(dest => dest.WorkerName, opt => opt.MapFrom(src => src.Worker.Name))
                .ForMember(dest => dest.ServiceName, opt => opt.MapFrom(src => src.Appointment.Service.Name));
        }
    }
}
