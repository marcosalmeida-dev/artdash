/*
    Programas de pontos: atualiza um banco criado ANTES desta funcionalidade (EnsureCreated não cria tabelas
    novas num banco existente), sem precisar recriá-lo.

      - LoyaltyPrograms:    programas de pontos da empresa (regra por valor gasto ou por quantidade de produtos,
                            pontos a cada passo, produtos participantes em JSON, vigência, meta/prêmio)
      - LoyaltyAdjustments: lançamentos manuais de pontos (créditos e débitos/trocas) por cliente e programa

    A pontuação não é gravada: é calculada a partir dos pedidos entregues feitos dentro da vigência, somando os
    lançamentos manuais. Nenhum dado existente é alterado.

    Idempotente: pode ser executado quantas vezes quiser. Uso (dev):
      sqlcmd -S "localhost,1433" -d ArtDash_Dev -U artdash_dev -P "<senha>" -C -b -i scripts/sql/004-loyalty-programs.sql
*/
SET NOCOUNT ON;
SET XACT_ABORT ON;

BEGIN TRANSACTION;

-- LoyaltyPrograms -----------------------------------------------------------------------------------
IF OBJECT_ID('dbo.LoyaltyPrograms', 'U') IS NULL
    CREATE TABLE dbo.LoyaltyPrograms (
        Id uniqueidentifier NOT NULL,
        [Name] nvarchar(100) NOT NULL,
        [Description] nvarchar(1000) NULL,
        RuleType int NOT NULL,
        Step decimal(18, 3) NOT NULL,
        PointsPerStep int NOT NULL,
        ProductIds nvarchar(max) NOT NULL,
        StartsOn date NOT NULL,
        EndsOn date NULL,
        IsActive bit NOT NULL,
        RewardPoints int NULL,
        RewardDescription nvarchar(200) NULL,
        CreatedAt datetime2 NOT NULL,
        CreatedBy nvarchar(150) NULL,
        UpdatedAt datetime2 NULL,
        UpdatedBy nvarchar(150) NULL,
        TenantId uniqueidentifier NOT NULL,
        DeletedAt datetime2 NULL,
        DeletedBy nvarchar(150) NULL,
        CONSTRAINT PK_LoyaltyPrograms PRIMARY KEY (Id),
        CONSTRAINT FK_LoyaltyPrograms_Tenants_TenantId FOREIGN KEY (TenantId) REFERENCES dbo.Tenants (Id)
    );

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_LoyaltyPrograms_TenantId' AND object_id = OBJECT_ID('dbo.LoyaltyPrograms'))
    CREATE INDEX IX_LoyaltyPrograms_TenantId ON dbo.LoyaltyPrograms (TenantId);

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_LoyaltyPrograms_TenantId_StartsOn' AND object_id = OBJECT_ID('dbo.LoyaltyPrograms'))
    CREATE INDEX IX_LoyaltyPrograms_TenantId_StartsOn ON dbo.LoyaltyPrograms (TenantId, StartsOn);

-- LoyaltyAdjustments --------------------------------------------------------------------------------
IF OBJECT_ID('dbo.LoyaltyAdjustments', 'U') IS NULL
    CREATE TABLE dbo.LoyaltyAdjustments (
        Id uniqueidentifier NOT NULL,
        ProgramId uniqueidentifier NOT NULL,
        CustomerId uniqueidentifier NOT NULL,
        Points int NOT NULL,
        Reason nvarchar(300) NOT NULL,
        CreatedAt datetime2 NOT NULL,
        CreatedBy nvarchar(150) NULL,
        UpdatedAt datetime2 NULL,
        UpdatedBy nvarchar(150) NULL,
        TenantId uniqueidentifier NOT NULL,
        CONSTRAINT PK_LoyaltyAdjustments PRIMARY KEY (Id),
        CONSTRAINT FK_LoyaltyAdjustments_Customers_CustomerId FOREIGN KEY (CustomerId) REFERENCES dbo.Customers (Id),
        CONSTRAINT FK_LoyaltyAdjustments_LoyaltyPrograms_ProgramId FOREIGN KEY (ProgramId) REFERENCES dbo.LoyaltyPrograms (Id),
        CONSTRAINT FK_LoyaltyAdjustments_Tenants_TenantId FOREIGN KEY (TenantId) REFERENCES dbo.Tenants (Id)
    );

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_LoyaltyAdjustments_CustomerId' AND object_id = OBJECT_ID('dbo.LoyaltyAdjustments'))
    CREATE INDEX IX_LoyaltyAdjustments_CustomerId ON dbo.LoyaltyAdjustments (CustomerId);

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_LoyaltyAdjustments_ProgramId' AND object_id = OBJECT_ID('dbo.LoyaltyAdjustments'))
    CREATE INDEX IX_LoyaltyAdjustments_ProgramId ON dbo.LoyaltyAdjustments (ProgramId);

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_LoyaltyAdjustments_TenantId' AND object_id = OBJECT_ID('dbo.LoyaltyAdjustments'))
    CREATE INDEX IX_LoyaltyAdjustments_TenantId ON dbo.LoyaltyAdjustments (TenantId);

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_LoyaltyAdjustments_TenantId_ProgramId_CustomerId' AND object_id = OBJECT_ID('dbo.LoyaltyAdjustments'))
    CREATE INDEX IX_LoyaltyAdjustments_TenantId_ProgramId_CustomerId ON dbo.LoyaltyAdjustments (TenantId, ProgramId, CustomerId);

COMMIT TRANSACTION;

PRINT 'Programas de pontos: tabelas LoyaltyPrograms e LoyaltyAdjustments prontas.';
