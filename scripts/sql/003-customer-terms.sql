/*
    Cadastro de clientes: atualiza um banco criado ANTES desta funcionalidade (EnsureCreated não altera tabelas
    existentes), sem precisar recriá-lo.

      - Customers.StateRegistration:  Inscrição Estadual da pessoa jurídica (só dígitos, ou "ISENTO")
      - Customers.MinimumOrderAmount: pedido mínimo do cliente (NULL segue o da loja; 0 = sem mínimo)

    Os clientes existentes ficam sem IE e seguindo o pedido mínimo da loja.

    Idempotente: pode ser executado quantas vezes quiser. Uso (dev):
      sqlcmd -S "localhost,1433" -d ArtDash_Dev -U artdash_dev -P "<senha>" -C -b -i scripts/sql/003-customer-terms.sql
*/
SET NOCOUNT ON;
SET XACT_ABORT ON;

BEGIN TRANSACTION;

IF COL_LENGTH('dbo.Customers', 'StateRegistration') IS NULL
    ALTER TABLE dbo.Customers ADD StateRegistration nvarchar(20) NULL;

IF COL_LENGTH('dbo.Customers', 'MinimumOrderAmount') IS NULL
    ALTER TABLE dbo.Customers ADD MinimumOrderAmount decimal(18, 2) NULL;

COMMIT TRANSACTION;

PRINT 'Customers: Inscrição Estadual e pedido mínimo prontos.';
