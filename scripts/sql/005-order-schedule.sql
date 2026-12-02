/*
    Agenda de entrega e fluxo de pedidos: atualiza um banco criado ANTES desta funcionalidade (EnsureCreated não
    altera tabelas existentes), sem precisar recriá-lo.

      - Tenants.Store_DeliveryDays:       dias da semana com entrega (flags: dom=1, seg=2 ... sáb=64; padrão seg-sáb)
      - Tenants.Store_DeliveryLeadDays:   antecedência mínima, em dias, da primeira data de entrega (padrão 1)
      - Tenants.Store_CustomerCanCancel:  cliente pode cancelar até o prazo (desligado: só enquanto pendente)
      - Tenants.Store_CancelDaysBefore:   prazo de cancelamento: dias antes da entrega (padrão 1)
      - Tenants.Store_CancelUntil:        prazo de cancelamento: horário do último dia (padrão 23:59)
      - Orders.ScheduledDate:             entrega prevista do pedido (data local da empresa)
      - Orders.IsRetroactive:             pedido lançado depois de entregue

    Os pedidos existentes ficam sem entrega prevista (o cliente só cancela os pendentes, como antes); os abertos
    recebem a data da rota planejada em que estão, quando houver.

    Idempotente: pode ser executado quantas vezes quiser. Uso (dev):
      sqlcmd -S "localhost,1433" -d ArtDash_Dev -U artdash_dev -P "<senha>" -C -b -i scripts/sql/005-order-schedule.sql
*/
SET NOCOUNT ON;
SET XACT_ABORT ON;

BEGIN TRANSACTION;

IF COL_LENGTH('dbo.Tenants', 'Store_DeliveryDays') IS NULL
    ALTER TABLE dbo.Tenants ADD Store_DeliveryDays int NOT NULL CONSTRAINT DF_Tenants_Store_DeliveryDays DEFAULT (126);

IF COL_LENGTH('dbo.Tenants', 'Store_DeliveryLeadDays') IS NULL
    ALTER TABLE dbo.Tenants ADD Store_DeliveryLeadDays int NOT NULL CONSTRAINT DF_Tenants_Store_DeliveryLeadDays DEFAULT (1);

IF COL_LENGTH('dbo.Tenants', 'Store_CustomerCanCancel') IS NULL
    ALTER TABLE dbo.Tenants ADD Store_CustomerCanCancel bit NOT NULL CONSTRAINT DF_Tenants_Store_CustomerCanCancel DEFAULT (1);

IF COL_LENGTH('dbo.Tenants', 'Store_CancelDaysBefore') IS NULL
    ALTER TABLE dbo.Tenants ADD Store_CancelDaysBefore int NOT NULL CONSTRAINT DF_Tenants_Store_CancelDaysBefore DEFAULT (1);

IF COL_LENGTH('dbo.Tenants', 'Store_CancelUntil') IS NULL
    ALTER TABLE dbo.Tenants ADD Store_CancelUntil time NOT NULL CONSTRAINT DF_Tenants_Store_CancelUntil DEFAULT ('23:59');

IF COL_LENGTH('dbo.Orders', 'ScheduledDate') IS NULL
    ALTER TABLE dbo.Orders ADD ScheduledDate date NULL;

IF COL_LENGTH('dbo.Orders', 'IsRetroactive') IS NULL
    ALTER TABLE dbo.Orders ADD IsRetroactive bit NOT NULL CONSTRAINT DF_Orders_IsRetroactive DEFAULT (0);

COMMIT TRANSACTION;

-- Separate batches: the new columns must exist before they are referenced.
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_Orders_TenantId_ScheduledDate' AND object_id = OBJECT_ID('dbo.Orders'))
    CREATE INDEX IX_Orders_TenantId_ScheduledDate ON dbo.Orders (TenantId, ScheduledDate);

-- Open orders (confirmed to out for delivery) on a run not finished (planned or in progress): the run's departure
-- date is their delivery date. Converted with the Brasília offset (UTC-3), the zone of the current companies.
UPDATE o
SET o.ScheduledDate = CAST(SWITCHOFFSET(CAST(d.ScheduledFor AS datetimeoffset), '-03:00') AS date)
FROM dbo.Orders o
JOIN dbo.Deliveries d ON d.Id = o.DeliveryId
WHERE o.ScheduledDate IS NULL
  AND o.Status IN (2, 3, 4, 5)
  AND d.Status IN (1, 2);

PRINT 'Agenda de entrega, prazo de cancelamento e pedidos retroativos prontos.';
