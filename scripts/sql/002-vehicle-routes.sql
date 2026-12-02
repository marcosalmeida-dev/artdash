/*
    Rotas dos veículos: atualiza um banco criado ANTES desta funcionalidade (EnsureCreated não altera tabelas
    existentes), sem precisar recriá-lo.

      - Vehicles:   nome, reserva, cor, motorista ao volante, fora de serviço e área de cobertura
                    (polígono, bairros/cidades e faixas de CEP, em JSON)
      - Orders:     veículo da rota do pedido (VehicleId) e se foi escolhido à mão; precisão da localização
      - Deliveries: troca de veículo no caminho (quebra)
      - Tenants:    regras de distribuição (automática, margem de empate) e precisão da localização da loja
      - Customers:  precisão da localização do endereço

    Depois das colunas, os pedidos que já estão em rotas abertas recebem o veículo da rota, e o motorista de
    uma rota em andamento passa a ser o motorista do veículo dela.

    Idempotente: pode ser executado quantas vezes quiser. Uso (dev):
      sqlcmd -S "localhost,1433" -d ArtDash_Dev -U artdash_dev -P "<senha>" -C -b -i scripts/sql/002-vehicle-routes.sql

    Os valores padrão são os do modelo: distribuição automática ligada, margem de empate de 1 km, nenhum
    veículo reserva ou fora de serviço, nenhuma área de cobertura (os pedidos ficam "sem veículo" até as
    áreas serem desenhadas em Cadastros › Veículos e "Redistribuir pedidos" ser usado).
*/
SET NOCOUNT ON;
SET XACT_ABORT ON;

BEGIN TRANSACTION;

-- Vehicles ------------------------------------------------------------------------------------------
IF COL_LENGTH('dbo.Vehicles', 'Name') IS NULL
    ALTER TABLE dbo.Vehicles ADD [Name] nvarchar(100) NULL;

IF COL_LENGTH('dbo.Vehicles', 'IsReserve') IS NULL
    ALTER TABLE dbo.Vehicles ADD IsReserve bit NOT NULL CONSTRAINT DF_Vehicles_IsReserve DEFAULT (0);

IF COL_LENGTH('dbo.Vehicles', 'Color') IS NULL
    ALTER TABLE dbo.Vehicles ADD Color nvarchar(7) NULL;

IF COL_LENGTH('dbo.Vehicles', 'DriverId') IS NULL
    ALTER TABLE dbo.Vehicles ADD DriverId uniqueidentifier NULL;

IF COL_LENGTH('dbo.Vehicles', 'OutOfServiceSince') IS NULL
    ALTER TABLE dbo.Vehicles ADD OutOfServiceSince datetime2 NULL;

IF COL_LENGTH('dbo.Vehicles', 'OutOfServiceReason') IS NULL
    ALTER TABLE dbo.Vehicles ADD OutOfServiceReason nvarchar(300) NULL;

IF COL_LENGTH('dbo.Vehicles', 'CoverageArea') IS NULL
    ALTER TABLE dbo.Vehicles ADD CoverageArea nvarchar(max) NOT NULL CONSTRAINT DF_Vehicles_CoverageArea DEFAULT (N'[]');

IF COL_LENGTH('dbo.Vehicles', 'CoverageDistricts') IS NULL
    ALTER TABLE dbo.Vehicles ADD CoverageDistricts nvarchar(max) NOT NULL CONSTRAINT DF_Vehicles_CoverageDistricts DEFAULT (N'[]');

IF COL_LENGTH('dbo.Vehicles', 'CoverageZipRanges') IS NULL
    ALTER TABLE dbo.Vehicles ADD CoverageZipRanges nvarchar(max) NOT NULL CONSTRAINT DF_Vehicles_CoverageZipRanges DEFAULT (N'[]');

-- Orders --------------------------------------------------------------------------------------------
IF COL_LENGTH('dbo.Orders', 'VehicleId') IS NULL
    ALTER TABLE dbo.Orders ADD VehicleId uniqueidentifier NULL;

IF COL_LENGTH('dbo.Orders', 'VehicleAssignedManually') IS NULL
    ALTER TABLE dbo.Orders ADD VehicleAssignedManually bit NOT NULL CONSTRAINT DF_Orders_VehicleAssignedManually DEFAULT (0);

IF COL_LENGTH('dbo.Orders', 'DeliveryAddress_Accuracy') IS NULL
    ALTER TABLE dbo.Orders ADD DeliveryAddress_Accuracy int NULL;

-- Deliveries ----------------------------------------------------------------------------------------
IF COL_LENGTH('dbo.Deliveries', 'PreviousVehicleId') IS NULL
    ALTER TABLE dbo.Deliveries ADD PreviousVehicleId uniqueidentifier NULL;

IF COL_LENGTH('dbo.Deliveries', 'VehicleChangedAt') IS NULL
    ALTER TABLE dbo.Deliveries ADD VehicleChangedAt datetime2 NULL;

IF COL_LENGTH('dbo.Deliveries', 'VehicleChangeReason') IS NULL
    ALTER TABLE dbo.Deliveries ADD VehicleChangeReason nvarchar(300) NULL;

-- Tenants and customers -----------------------------------------------------------------------------
IF COL_LENGTH('dbo.Tenants', 'Routing_AutoAssignOrders') IS NULL
    ALTER TABLE dbo.Tenants ADD Routing_AutoAssignOrders bit NOT NULL CONSTRAINT DF_Tenants_Routing_AutoAssignOrders DEFAULT (1);

IF COL_LENGTH('dbo.Tenants', 'Routing_TieToleranceKm') IS NULL
    ALTER TABLE dbo.Tenants ADD Routing_TieToleranceKm float NOT NULL CONSTRAINT DF_Tenants_Routing_TieToleranceKm DEFAULT (1);

IF COL_LENGTH('dbo.Tenants', 'Address_Accuracy') IS NULL
    ALTER TABLE dbo.Tenants ADD Address_Accuracy int NULL;

IF COL_LENGTH('dbo.Customers', 'Address_Accuracy') IS NULL
    ALTER TABLE dbo.Customers ADD Address_Accuracy int NULL;

COMMIT TRANSACTION;
GO

-- Constraints, indexes and data use the new columns: a separate batch, compiled after they exist.
SET NOCOUNT ON;
SET XACT_ABORT ON;

BEGIN TRANSACTION;

IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = 'FK_Vehicles_Drivers_DriverId')
    ALTER TABLE dbo.Vehicles ADD CONSTRAINT FK_Vehicles_Drivers_DriverId
        FOREIGN KEY (DriverId) REFERENCES dbo.Drivers (Id) ON DELETE NO ACTION;

IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = 'FK_Orders_Vehicles_VehicleId')
    ALTER TABLE dbo.Orders ADD CONSTRAINT FK_Orders_Vehicles_VehicleId
        FOREIGN KEY (VehicleId) REFERENCES dbo.Vehicles (Id) ON DELETE NO ACTION;

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_Vehicles_DriverId' AND object_id = OBJECT_ID('dbo.Vehicles'))
    CREATE INDEX IX_Vehicles_DriverId ON dbo.Vehicles (DriverId);

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_Orders_TenantId_VehicleId_Status' AND object_id = OBJECT_ID('dbo.Orders'))
    CREATE INDEX IX_Orders_TenantId_VehicleId_Status ON dbo.Orders (TenantId, VehicleId, [Status]);

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_Deliveries_VehicleId' AND object_id = OBJECT_ID('dbo.Deliveries'))
    CREATE INDEX IX_Deliveries_VehicleId ON dbo.Deliveries (VehicleId);

-- Orders already on a planned or in-progress run belong to that run's vehicle (status 1 = Planned, 2 = InProgress).
UPDATE o
SET o.VehicleId = d.VehicleId,
    o.VehicleAssignedManually = 1
FROM dbo.Orders AS o
JOIN dbo.Deliveries AS d ON d.Id = o.DeliveryId
WHERE o.VehicleId IS NULL
  AND d.[Status] IN (1, 2);

-- The driver of a run on the road is at the wheel of its vehicle (only where nobody is linked yet).
UPDATE v
SET v.DriverId = d.DriverId
FROM dbo.Vehicles AS v
JOIN dbo.Deliveries AS d ON d.VehicleId = v.Id AND d.[Status] = 2
WHERE v.DriverId IS NULL
  AND NOT EXISTS (SELECT 1 FROM dbo.Vehicles AS other WHERE other.DriverId = d.DriverId);

COMMIT TRANSACTION;
GO

SELECT TABLE_NAME + '.' + COLUMN_NAME AS [Colunas das rotas]
FROM INFORMATION_SCHEMA.COLUMNS
WHERE (TABLE_NAME = 'Vehicles' AND COLUMN_NAME IN ('Name', 'IsReserve', 'Color', 'DriverId', 'OutOfServiceSince', 'OutOfServiceReason',
                                                    'CoverageArea', 'CoverageDistricts', 'CoverageZipRanges'))
   OR (TABLE_NAME = 'Orders' AND COLUMN_NAME IN ('VehicleId', 'VehicleAssignedManually', 'DeliveryAddress_Accuracy'))
   OR (TABLE_NAME = 'Deliveries' AND COLUMN_NAME IN ('PreviousVehicleId', 'VehicleChangedAt', 'VehicleChangeReason'))
   OR (TABLE_NAME = 'Tenants' AND COLUMN_NAME IN ('Routing_AutoAssignOrders', 'Routing_TieToleranceKm', 'Address_Accuracy'))
   OR (TABLE_NAME = 'Customers' AND COLUMN_NAME = 'Address_Accuracy')
ORDER BY TABLE_NAME, ORDINAL_POSITION;
