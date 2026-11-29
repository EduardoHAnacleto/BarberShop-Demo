USE master;
GO

IF NOT EXISTS (SELECT name FROM sys.databases WHERE name = 'barbershop')
BEGIN
    CREATE DATABASE barbershop;
END
GO

USE barbershop;
GO

-- =============================================
-- Services
-- =============================================
IF NOT EXISTS (SELECT * FROM sys.objects
    WHERE object_id = OBJECT_ID(N'[dbo].[Services]') AND type = 'U')
BEGIN
    CREATE TABLE [dbo].[Services] (
        [ServiceId]          INT            NOT NULL IDENTITY(1,1),
        [ServiceName]        NVARCHAR(100)  NOT NULL,
        [ServiceDescription] NVARCHAR(500)  NOT NULL DEFAULT '',
        [ServiceDuration]    INT            NOT NULL,
        [ServicePrice]       DECIMAL(10,2)  NOT NULL,
        [CreatedAt]          DATETIME2      NOT NULL DEFAULT GETUTCDATE(),
        [LastUpdatedAt]      DATETIME2      NULL,

        CONSTRAINT [PK_Services] PRIMARY KEY ([ServiceId])
    );
END
GO

-- =============================================
-- Customers
-- =============================================
IF NOT EXISTS (SELECT * FROM sys.objects
    WHERE object_id = OBJECT_ID(N'[dbo].[Customers]') AND type = 'U')
BEGIN
    CREATE TABLE [dbo].[Customers] (
        [CustomerId]          INT            NOT NULL IDENTITY(1,1),
        [CustomerName]        NVARCHAR(100)  NOT NULL,
        [CustomerDateOfBirth] DATETIME2      NULL,
        [CustomerEmail]       NVARCHAR(200)  NOT NULL DEFAULT '',
        [CustomerPhoneNumber] NVARCHAR(20)   NOT NULL DEFAULT '',
        [CreatedAt]           DATETIME2      NOT NULL DEFAULT GETUTCDATE(),
        [LastUpdatedAt]       DATETIME2      NULL,

        CONSTRAINT [PK_Customers] PRIMARY KEY ([CustomerId])
    );
END
GO

-- =============================================
-- Workers
-- =============================================
IF NOT EXISTS (SELECT * FROM sys.objects
    WHERE object_id = OBJECT_ID(N'[dbo].[Workers]') AND type = 'U')
BEGIN
    CREATE TABLE [dbo].[Workers] (
        [WorkerId]          INT            NOT NULL IDENTITY(1,1),
        [WorkerName]        NVARCHAR(100)  NOT NULL,
        [WorkerDateOfBirth] DATETIME2      NULL,
        [WorkerAddress]     NVARCHAR(200)  NOT NULL DEFAULT '',
        [WorkerPosition]    NVARCHAR(100)  NOT NULL DEFAULT '',
        [WorkerPhoneNumber] NVARCHAR(20)   NOT NULL DEFAULT '',
        [WorkerWagePerHour] DECIMAL(10,2)  NOT NULL,
        [Email]             NVARCHAR(200)  NOT NULL DEFAULT '',
        [CreatedAt]         DATETIME2      NOT NULL DEFAULT GETUTCDATE(),
        [LastUpdatedAt]     DATETIME2      NULL,

        CONSTRAINT [PK_Workers] PRIMARY KEY ([WorkerId])
    );
END
GO

-- =============================================
-- WorkersService (join gerada pelo EF HasMany/WithMany)
-- =============================================
IF NOT EXISTS (SELECT * FROM sys.objects
    WHERE object_id = OBJECT_ID(N'[dbo].[WorkersService]') AND type = 'U')
BEGIN
    CREATE TABLE [dbo].[WorkersService] (
        [ProvidedServicesId] INT NOT NULL,
        [WorkerId]           INT NOT NULL,

        CONSTRAINT [PK_WorkersService]
            PRIMARY KEY ([ProvidedServicesId], [WorkerId]),

        CONSTRAINT [FK_WorkersService_Services] FOREIGN KEY ([ProvidedServicesId])
            REFERENCES [dbo].[Services] ([ServiceId]),

        CONSTRAINT [FK_WorkersService_Workers] FOREIGN KEY ([WorkerId])
            REFERENCES [dbo].[Workers] ([WorkerId])
    );
END
GO

-- =============================================
-- WorkerServices (entidade join explícita)
-- =============================================
IF NOT EXISTS (SELECT * FROM sys.objects
    WHERE object_id = OBJECT_ID(N'[dbo].[WorkerServices]') AND type = 'U')
BEGIN
    CREATE TABLE [dbo].[WorkerServices] (
        [WSWorkerId]  INT NOT NULL,
        [WSServiceId] INT NOT NULL,

        CONSTRAINT [PK_WorkerServices]
            PRIMARY KEY ([WSWorkerId], [WSServiceId]),

        CONSTRAINT [FK_WorkerServices_Workers] FOREIGN KEY ([WSWorkerId])
            REFERENCES [dbo].[Workers] ([WorkerId]),

        CONSTRAINT [FK_WorkerServices_Services] FOREIGN KEY ([WSServiceId])
            REFERENCES [dbo].[Services] ([ServiceId])
    );
END
GO

-- =============================================
-- Users
-- =============================================
IF NOT EXISTS (SELECT * FROM sys.objects
    WHERE object_id = OBJECT_ID(N'[dbo].[Users]') AND type = 'U')
BEGIN
    CREATE TABLE [dbo].[Users] (
        [UserId]                  INT            NOT NULL IDENTITY(1,1),
        [UserEmail]               NVARCHAR(200)  NOT NULL,
        [UserPasswordHash]        NVARCHAR(500)  NOT NULL DEFAULT '',
        [UserRole]                INT            NOT NULL DEFAULT 0,
        [UserIsActive]            BIT            NOT NULL DEFAULT 1,
        [UserCreatedAt]           DATETIME2      NOT NULL DEFAULT GETUTCDATE(),
        [UserFailedLoginAttempts] INT            NOT NULL DEFAULT 0,
        [UserLockoutEnd]          DATETIME2      NULL,
        [UserGoogleId]            NVARCHAR(200)  NULL,
        [UserCustomerId]          INT            NULL,
        [UserWorkerId]            INT            NULL,
        [UserSecurityStamp]       NVARCHAR(64)   NOT NULL
            CONSTRAINT [DF_Users_SecurityStamp] DEFAULT (CONVERT(NVARCHAR(64), NEWID())),
        [UserPasswordResetToken]           NVARCHAR(128) NULL,
        [UserPasswordResetTokenExpiresAt]  DATETIME2     NULL,

        CONSTRAINT [PK_Users] PRIMARY KEY ([UserId]),

        CONSTRAINT [FK_Users_Customers] FOREIGN KEY ([UserCustomerId])
            REFERENCES [dbo].[Customers] ([CustomerId]),

        CONSTRAINT [FK_Users_Workers] FOREIGN KEY ([UserWorkerId])
            REFERENCES [dbo].[Workers] ([WorkerId])
    );
END
GO

-- Migration: add UserSecurityStamp to databases created before JWT revocation
-- support. NEWID() default backfills a unique stamp for every existing user.
IF COL_LENGTH('dbo.Users', 'UserSecurityStamp') IS NULL
BEGIN
    ALTER TABLE [dbo].[Users]
        ADD [UserSecurityStamp] NVARCHAR(64) NOT NULL
            CONSTRAINT [DF_Users_SecurityStamp] DEFAULT (CONVERT(NVARCHAR(64), NEWID()));
END
GO

-- Migration: add forgot-password token columns to databases created before
-- the reset-password feature.
IF COL_LENGTH('dbo.Users', 'UserPasswordResetToken') IS NULL
BEGIN
    ALTER TABLE [dbo].[Users]
        ADD [UserPasswordResetToken] NVARCHAR(128) NULL;
END
GO

IF COL_LENGTH('dbo.Users', 'UserPasswordResetTokenExpiresAt') IS NULL
BEGIN
    ALTER TABLE [dbo].[Users]
        ADD [UserPasswordResetTokenExpiresAt] DATETIME2 NULL;
END
GO

-- =============================================
-- Appointments
-- =============================================
IF NOT EXISTS (SELECT * FROM sys.objects
    WHERE object_id = OBJECT_ID(N'[dbo].[Appointments]') AND type = 'U')
BEGIN
    CREATE TABLE [dbo].[Appointments] (
        [AppointmentId]           INT            NOT NULL IDENTITY(1,1),
        [AppointmentWorkerId]     INT            NOT NULL,
        [AppointmentCustomerId]   INT            NOT NULL,
        [AppointmentServiceId]    INT            NOT NULL,
        [AppointmentScheduledFor] DATETIME2      NOT NULL,
        [AppointmentServicePrice] DECIMAL(10,2)  NOT NULL DEFAULT 0,
        [AppointmentStatus]       INT            NOT NULL DEFAULT 0,
        [AppointmentCompletedAt]  DATETIME2      NULL,
        [AppointmentExtraDetails] NVARCHAR(500)  NOT NULL DEFAULT '',
        [CreatedAt]               DATETIME2      NOT NULL DEFAULT GETUTCDATE(),
        [LastUpdatedAt]           DATETIME2      NULL,
        [AppointmentRecurrenceId] UNIQUEIDENTIFIER NULL,
        [AppointmentReminder24hSentAt] DATETIME2 NULL,
        [AppointmentReminder1hSentAt]  DATETIME2 NULL,

        CONSTRAINT [PK_Appointments] PRIMARY KEY ([AppointmentId]),

        CONSTRAINT [FK_Appointments_Workers] FOREIGN KEY ([AppointmentWorkerId])
            REFERENCES [dbo].[Workers] ([WorkerId]),

        CONSTRAINT [FK_Appointments_Customers] FOREIGN KEY ([AppointmentCustomerId])
            REFERENCES [dbo].[Customers] ([CustomerId]),

        CONSTRAINT [FK_Appointments_Services] FOREIGN KEY ([AppointmentServiceId])
            REFERENCES [dbo].[Services] ([ServiceId])
    );
END
GO

-- Migration: add AppointmentRecurrenceId to databases created before the
-- recurring-booking feature.
IF COL_LENGTH('dbo.Appointments', 'AppointmentRecurrenceId') IS NULL
BEGIN
    ALTER TABLE [dbo].[Appointments]
        ADD [AppointmentRecurrenceId] UNIQUEIDENTIFIER NULL;
END
GO

-- Migration: add reminder-sent tracking columns to databases created before
-- the appointment-reminder feature.
IF COL_LENGTH('dbo.Appointments', 'AppointmentReminder24hSentAt') IS NULL
BEGIN
    ALTER TABLE [dbo].[Appointments]
        ADD [AppointmentReminder24hSentAt] DATETIME2 NULL;
END
GO

IF COL_LENGTH('dbo.Appointments', 'AppointmentReminder1hSentAt') IS NULL
BEGIN
    ALTER TABLE [dbo].[Appointments]
        ADD [AppointmentReminder1hSentAt] DATETIME2 NULL;
END
GO

-- =============================================
-- BusinessSchedules
-- =============================================
IF NOT EXISTS (SELECT * FROM sys.objects
    WHERE object_id = OBJECT_ID(N'[dbo].[BusinessSchedules]') AND type = 'U')
BEGIN
    CREATE TABLE [dbo].[BusinessSchedules] (
        [Id]         INT  NOT NULL IDENTITY(1,1),
        [DayOfWeek]  INT  NOT NULL,
        [IsOpen]     BIT  NOT NULL DEFAULT 0,
        [OpenTime]   TIME NULL,
        [CloseTime]  TIME NULL,
        [BreakStart] TIME NULL,
        [BreakEnd]   TIME NULL,

        CONSTRAINT [PK_BusinessSchedules] PRIMARY KEY ([Id]),
        CONSTRAINT [UQ_BusinessSchedules_DayOfWeek] UNIQUE ([DayOfWeek])
    );
END
GO

-- =============================================
-- WorkingHours
-- =============================================
IF NOT EXISTS (SELECT * FROM sys.objects
    WHERE object_id = OBJECT_ID(N'[dbo].[WorkingHours]') AND type = 'U')
BEGIN
    CREATE TABLE [dbo].[WorkingHours] (
        [Id]                 INT            NOT NULL IDENTITY(1,1),
        [HolidayClosedFrom]  DATETIME2      NOT NULL,
        [HolidayClosedUntil] DATETIME2      NULL,
        [HolidayReason]      NVARCHAR(200)  NOT NULL DEFAULT '',
        [ClosureType]        INT            NOT NULL DEFAULT 0,

        CONSTRAINT [PK_WorkingHours] PRIMARY KEY ([Id])
    );
END
GO

-- =============================================
-- Reviews
-- =============================================
IF NOT EXISTS (SELECT * FROM sys.objects
    WHERE object_id = OBJECT_ID(N'[dbo].[Reviews]') AND type = 'U')
BEGIN
    CREATE TABLE [dbo].[Reviews] (
        [ReviewId]            INT            NOT NULL IDENTITY(1,1),
        [ReviewAppointmentId] INT            NOT NULL,
        [ReviewCustomerId]    INT            NOT NULL,
        [ReviewWorkerId]      INT            NOT NULL,
        [ReviewRating]        INT            NOT NULL,
        [ReviewComment]       NVARCHAR(1000) NOT NULL DEFAULT '',
        [CreatedAt]           DATETIME2      NOT NULL DEFAULT GETUTCDATE(),

        CONSTRAINT [PK_Reviews] PRIMARY KEY ([ReviewId]),

        CONSTRAINT [FK_Reviews_Appointments] FOREIGN KEY ([ReviewAppointmentId])
            REFERENCES [dbo].[Appointments] ([AppointmentId]) ON DELETE CASCADE,

        CONSTRAINT [FK_Reviews_Customers] FOREIGN KEY ([ReviewCustomerId])
            REFERENCES [dbo].[Customers] ([CustomerId]),

        CONSTRAINT [FK_Reviews_Workers] FOREIGN KEY ([ReviewWorkerId])
            REFERENCES [dbo].[Workers] ([WorkerId]),

        -- One review per appointment.
        CONSTRAINT [UQ_Reviews_AppointmentId] UNIQUE ([ReviewAppointmentId])
    );
END
GO

-- =============================================
-- Waitlist
-- =============================================
IF NOT EXISTS (SELECT * FROM sys.objects
    WHERE object_id = OBJECT_ID(N'[dbo].[Waitlist]') AND type = 'U')
BEGIN
    CREATE TABLE [dbo].[Waitlist] (
        [WaitlistId]            INT       NOT NULL IDENTITY(1,1),
        [WaitlistCustomerId]    INT       NOT NULL,
        [WaitlistWorkerId]      INT       NOT NULL,
        [WaitlistServiceId]     INT       NOT NULL,
        [WaitlistPreferredDate] DATETIME2 NOT NULL,
        [CreatedAt]             DATETIME2 NOT NULL DEFAULT GETUTCDATE(),
        [WaitlistNotifiedAt]    DATETIME2 NULL,

        CONSTRAINT [PK_Waitlist] PRIMARY KEY ([WaitlistId]),

        CONSTRAINT [FK_Waitlist_Customers] FOREIGN KEY ([WaitlistCustomerId])
            REFERENCES [dbo].[Customers] ([CustomerId]) ON DELETE CASCADE,

        CONSTRAINT [FK_Waitlist_Workers] FOREIGN KEY ([WaitlistWorkerId])
            REFERENCES [dbo].[Workers] ([WorkerId]),

        CONSTRAINT [FK_Waitlist_Services] FOREIGN KEY ([WaitlistServiceId])
            REFERENCES [dbo].[Services] ([ServiceId])
    );
END
GO

-- =============================================
-- WorkerSchedules
-- =============================================
IF NOT EXISTS (SELECT * FROM sys.objects
    WHERE object_id = OBJECT_ID(N'[dbo].[WorkerSchedules]') AND type = 'U')
BEGIN
    CREATE TABLE [dbo].[WorkerSchedules] (
        [Id]         INT  NOT NULL IDENTITY(1,1),
        [WorkerId]   INT  NOT NULL,
        [DayOfWeek]  INT  NOT NULL,
        [IsOpen]     BIT  NOT NULL DEFAULT 0,
        [OpenTime]   TIME NULL,
        [CloseTime]  TIME NULL,
        [BreakStart] TIME NULL,
        [BreakEnd]   TIME NULL,

        CONSTRAINT [PK_WorkerSchedules] PRIMARY KEY ([Id]),
        CONSTRAINT [UQ_WorkerSchedules_WorkerId_DayOfWeek] UNIQUE ([WorkerId], [DayOfWeek]),

        CONSTRAINT [FK_WorkerSchedules_Workers] FOREIGN KEY ([WorkerId])
            REFERENCES [dbo].[Workers] ([WorkerId]) ON DELETE CASCADE
    );
END
GO

-- =============================================
-- Indexes
-- =============================================
IF NOT EXISTS (SELECT * FROM sys.indexes WHERE name = 'IX_Users_Email')
    CREATE INDEX [IX_Users_Email]
        ON [dbo].[Users] ([UserEmail]);
GO

IF NOT EXISTS (SELECT * FROM sys.indexes WHERE name = 'IX_Appointments_WorkerId')
    CREATE INDEX [IX_Appointments_WorkerId]
        ON [dbo].[Appointments] ([AppointmentWorkerId]);
GO

IF NOT EXISTS (SELECT * FROM sys.indexes WHERE name = 'IX_Appointments_CustomerId')
    CREATE INDEX [IX_Appointments_CustomerId]
        ON [dbo].[Appointments] ([AppointmentCustomerId]);
GO

IF NOT EXISTS (SELECT * FROM sys.indexes WHERE name = 'IX_Appointments_ScheduledFor')
    CREATE INDEX [IX_Appointments_ScheduledFor]
        ON [dbo].[Appointments] ([AppointmentScheduledFor]);
GO

-- ---------------------------------------------------------------------------
-- Appointments.AppointmentServicePrice — the price charged, stored per booking
--
-- Revenue used to be summed from Services.ServicePrice, the price as it is
-- today, so raising the price of a haircut rewrote every haircut ever
-- completed and last quarter's reported revenue moved. The booking now carries
-- what it was worth when it was made.
--
-- For a database that already has the table: add the column, then fill the
-- existing rows from the current price list. That is the best available
-- estimate of what was charged — the old figures were computed that way, so
-- nothing moves at the moment of the change; it only stops moving afterwards.
--
-- The UPDATE goes through EXEC on purpose. SQL Server compiles a batch as a
-- unit, so an UPDATE naming a column that the ALTER above it adds fails on
-- "Invalid column name" — the column does not exist yet at compile time.
-- EXEC compiles its string when it runs, by which point it does.
-- ---------------------------------------------------------------------------
IF NOT EXISTS (
    SELECT * FROM sys.columns
    WHERE object_id = OBJECT_ID(N'[dbo].[Appointments]')
      AND name = 'AppointmentServicePrice')
BEGIN
    ALTER TABLE [dbo].[Appointments]
        ADD [AppointmentServicePrice] DECIMAL(10,2) NOT NULL
            CONSTRAINT [DF_Appointments_ServicePrice] DEFAULT (0);

    EXEC('UPDATE a SET a.[AppointmentServicePrice] = s.[ServicePrice]
          FROM [dbo].[Appointments] a
          INNER JOIN [dbo].[Services] s ON s.[ServiceId] = a.[AppointmentServiceId];');
END
GO

-- Filtered indexes require this SET option; without it CREATE INDEX fails,
-- and so does every later INSERT, UPDATE or DELETE on the table once the
-- index exists. sqlcmd runs with it OFF unless started with -I.
SET QUOTED_IDENTIFIER ON;
GO

-- ---------------------------------------------------------------------------
-- At most one active booking per worker per start time.
--
-- The backstop, not the main guard. AppointmentsService reads "is this
-- slot free" and then inserts, and it does both while holding an
-- application lock on the worker (sp_getapplock, see
-- UnitOfWork.RunLockedAsync), so two bookings for one worker are checked
-- one after the other and cannot both pass. That is what stops overlaps
-- (60 minutes at 10:00, 30 at 10:30), which no index can express.
--
-- This index catches what bypasses the lock. Every write in
-- AppointmentsService that puts a booking on a calendar takes it (a
-- booking, a recurring series, a reschedule, a delay, reactivating a
-- cancelled booking), so what is left is a hand-written UPDATE, or a write
-- path added later that forgets to. Two active bookings for the same worker
-- at the same start time still cannot both land. Filtered to the live
-- statuses so a cancelled (3) or deleted (4) booking releases the slot.
--
-- Neither is a serializable transaction around the check and the insert,
-- which was tried first: its range locks were wide enough that bookings for
-- different times of the same worker deadlocked each other.
--
-- A database that already holds two active bookings for the same worker and
-- start time (the race this index exists to stop) cannot take the index, and
-- CREATE UNIQUE INDEX would fail on the duplicate key. That is checked first
-- and reported in plain words, and the script stops rather than guess: which
-- of two customers keeps the slot is the shop's decision, not a script's.
-- Run it with sqlcmd -b (docker-compose.yml does), or an error here scrolls
-- past and the rest of the script carries on as if all were well.
-- ---------------------------------------------------------------------------
IF NOT EXISTS (SELECT * FROM sys.indexes WHERE name = 'UX_Appointments_Worker_ScheduledFor_Active')
BEGIN
    IF EXISTS (
        SELECT 1
        FROM [dbo].[Appointments]
        WHERE [AppointmentStatus] IN (0, 1)
        GROUP BY [AppointmentWorkerId], [AppointmentScheduledFor]
        HAVING COUNT(*) > 1)
    BEGIN
        RAISERROR(N'Cannot create UX_Appointments_Worker_ScheduledFor_Active: some workers have more than one active (Scheduled or OnGoing) appointment at the same start time. This script will not choose which booking to keep. List them with: SELECT AppointmentWorkerId, AppointmentScheduledFor, COUNT(*) FROM dbo.Appointments WHERE AppointmentStatus IN (0, 1) GROUP BY AppointmentWorkerId, AppointmentScheduledFor HAVING COUNT(*) > 1; then cancel (status 3) or move the extra bookings and run this script again.', 16, 1);
    END
    ELSE
    BEGIN
        CREATE UNIQUE INDEX [UX_Appointments_Worker_ScheduledFor_Active]
            ON [dbo].[Appointments] ([AppointmentWorkerId], [AppointmentScheduledFor])
            WHERE [AppointmentStatus] IN (0, 1);
    END
END
GO

IF NOT EXISTS (SELECT * FROM sys.indexes WHERE name = 'IX_Reviews_WorkerId')
    CREATE INDEX [IX_Reviews_WorkerId]
        ON [dbo].[Reviews] ([ReviewWorkerId]);
GO

IF NOT EXISTS (SELECT * FROM sys.indexes WHERE name = 'IX_Waitlist_WorkerId_PreferredDate')
    CREATE INDEX [IX_Waitlist_WorkerId_PreferredDate]
        ON [dbo].[Waitlist] ([WaitlistWorkerId], [WaitlistPreferredDate]);
GO

IF NOT EXISTS (SELECT * FROM sys.indexes WHERE name = 'IX_Appointments_Status')
    CREATE INDEX [IX_Appointments_Status]
        ON [dbo].[Appointments] ([AppointmentStatus]);
GO

-- ---------------------------------------------------------------------------
-- A date of birth that was never given is NULL, not 0001-01-01.
--
-- Customer defaulted to DateTime.MinValue, and Worker's column could not be
-- NULL, so a customer or a barber saved without a date of birth was stored as
-- born on 0001-01-01. The admin listed them as born in year 1, sorted them as
-- the oldest, and the CSV export carried the date. Every customer made by a
-- booking through /book was one of them.
--
-- For a database that already has the tables: let the worker column hold
-- NULL, then turn the year-1 dates of both into NULL. The UPDATE is a batch
-- of its own after the ALTER, for the same compile-time reason as the price
-- column above. Safe to run again: nothing is left to change the second time.
-- ---------------------------------------------------------------------------
IF EXISTS (
    SELECT * FROM sys.columns
    WHERE object_id = OBJECT_ID(N'[dbo].[Workers]')
      AND name = 'WorkerDateOfBirth'
      AND is_nullable = 0)
BEGIN
    ALTER TABLE [dbo].[Workers] ALTER COLUMN [WorkerDateOfBirth] DATETIME2 NULL;
END
GO

UPDATE [dbo].[Workers] SET [WorkerDateOfBirth] = NULL
WHERE [WorkerDateOfBirth] = '0001-01-01';
UPDATE [dbo].[Customers] SET [CustomerDateOfBirth] = NULL
WHERE [CustomerDateOfBirth] = '0001-01-01';
GO

-- =============================================
-- Seed — BusinessSchedules
-- =============================================
IF NOT EXISTS (SELECT 1 FROM [dbo].[BusinessSchedules])
BEGIN
    INSERT INTO [dbo].[BusinessSchedules]
        ([DayOfWeek], [IsOpen], [OpenTime], [CloseTime], [BreakStart], [BreakEnd])
    VALUES
        (0, 0, NULL,     NULL,     NULL,     NULL    ),  -- Sunday    — fechado
        (1, 1, '09:00', '18:00', '12:00', '13:00'   ),  -- Monday
        (2, 1, '09:00', '18:00', '12:00', '13:00'   ),  -- Tuesday
        (3, 1, '09:00', '18:00', '12:00', '13:00'   ),  -- Wednesday
        (4, 1, '09:00', '18:00', '12:00', '13:00'   ),  -- Thursday
        (5, 1, '09:00', '18:00', '12:00', '13:00'   ),  -- Friday
        (6, 1, '10:30', '16:00', NULL,     NULL      );  -- Saturday
END
GO

-- =============================================
-- Seed — Admin user (senha: Admin@123)
-- =============================================
IF NOT EXISTS (SELECT 1 FROM [dbo].[Users] WHERE [UserEmail] = 'admin@barbershop.com')
BEGIN
    INSERT INTO [dbo].[Users] (
        [UserEmail],
        [UserPasswordHash],
        [UserRole],
        [UserIsActive],
        [UserCreatedAt],
        [UserFailedLoginAttempts]
    )
    VALUES (
        'admin@barbershop.com',
        '$2b$11$cD04dd4G8a7aCXrOcytdb.DxlMxiFpPI6RX/LxK15/G.hdfMlbYNi',
        3,
        1,
        GETUTCDATE(),
        0
    );
END
GO

-- =============================================
-- Seed — Test worker (password: Worker@123)
-- =============================================
IF NOT EXISTS (SELECT 1 FROM [dbo].[Workers] WHERE [Email] = 'carlos@barbershop.com')
BEGIN
    INSERT INTO [dbo].[Workers] (
        [WorkerName], [WorkerDateOfBirth], [WorkerAddress],
        [WorkerPosition], [WorkerPhoneNumber], [WorkerWagePerHour], [Email]
    )
    VALUES (
        'Carlos Silva', '1990-05-15', 'Rua das Flores 123',
        'Barber', '+55 11 99999-0001', 25.00, 'carlos@barbershop.com'
    );

    DECLARE @workerId INT = SCOPE_IDENTITY();

    INSERT INTO [dbo].[Users] (
        [UserEmail], [UserPasswordHash], [UserRole],
        [UserIsActive], [UserCreatedAt], [UserFailedLoginAttempts], [UserWorkerId]
    )
    VALUES (
        'carlos@barbershop.com',
        '$2b$11$zcq0Z3iGdwjj1KXHPsp04ueC6UbcYihSPee5t4HFa.qiJvsxztuCC',
        1,
        1,
        GETUTCDATE(),
        0,
        @workerId
    );
END
GO