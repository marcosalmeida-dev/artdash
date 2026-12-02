/*
    Integração com o rastreador BMS: atualiza um banco criado ANTES desta funcionalidade
    (EnsureCreated não altera tabelas existentes), sem precisar recriá-lo.

      - Tenants:  configuração do rastreador por empresa (tipo owned "Tracker", colunas Tracker_*)
      - Vehicles: TrackerId (vínculo opcional com o veículo da BMS)

    Idempotente: pode ser executado quantas vezes quiser. Uso (dev):
      sqlcmd -S "localhost,1433" -d ArtDash_Dev -U artdash_dev -P "<senha>" -C -b -i scripts/sql/001-tracker-integration.sql

    Os valores padrão das colunas são os do modelo (TenantTrackerSettings): integração desligada,
    consulta a cada 30 s, alimenta as entregas, "sem sinal" após 30 min.
*/
SET NOCOUNT ON;
SET XACT_ABORT ON;

BEGIN TRANSACTION;

IF COL_LENGTH('dbo.Tenants', 'Tracker_Enabled') IS NULL
    ALTER TABLE dbo.Tenants ADD Tracker_Enabled bit NOT NULL CONSTRAINT DF_Tenants_Tracker_Enabled DEFAULT (0);

IF COL_LENGTH('dbo.Tenants', 'Tracker_Username') IS NULL
    ALTER TABLE dbo.Tenants ADD Tracker_Username nvarchar(150) NULL;

IF COL_LENGTH('dbo.Tenants', 'Tracker_PasswordProtected') IS NULL
    ALTER TABLE dbo.Tenants ADD Tracker_PasswordProtected nvarchar(2000) NULL;

IF COL_LENGTH('dbo.Tenants', 'Tracker_AppId') IS NULL
    ALTER TABLE dbo.Tenants ADD Tracker_AppId nvarchar(100) NULL;

IF COL_LENGTH('dbo.Tenants', 'Tracker_PollingIntervalSeconds') IS NULL
    ALTER TABLE dbo.Tenants ADD Tracker_PollingIntervalSeconds int NOT NULL CONSTRAINT DF_Tenants_Tracker_PollingIntervalSeconds DEFAULT (30);

IF COL_LENGTH('dbo.Tenants', 'Tracker_FeedDeliveries') IS NULL
    ALTER TABLE dbo.Tenants ADD Tracker_FeedDeliveries bit NOT NULL CONSTRAINT DF_Tenants_Tracker_FeedDeliveries DEFAULT (1);

IF COL_LENGTH('dbo.Tenants', 'Tracker_OfflineAfterMinutes') IS NULL
    ALTER TABLE dbo.Tenants ADD Tracker_OfflineAfterMinutes int NOT NULL CONSTRAINT DF_Tenants_Tracker_OfflineAfterMinutes DEFAULT (30);

IF COL_LENGTH('dbo.Vehicles', 'TrackerId') IS NULL
    ALTER TABLE dbo.Vehicles ADD TrackerId nvarchar(50) NULL;

COMMIT TRANSACTION;

SELECT TABLE_NAME + '.' + COLUMN_NAME AS [Colunas do rastreador]
FROM INFORMATION_SCHEMA.COLUMNS
WHERE (TABLE_NAME = 'Tenants' AND COLUMN_NAME LIKE 'Tracker[_]%')
   OR (TABLE_NAME = 'Vehicles' AND COLUMN_NAME = 'TrackerId')
ORDER BY TABLE_NAME, ORDINAL_POSITION;
