-- Base de ejemplo para probar SafeDelete. Todos los datos son inventados.
-- Relaciones que cubre:
--   CASCADE:   Pacientes <- Citas <- Notas
--   NO ACTION: Pacientes <- Facturas   (bloquea el DELETE si el paciente tiene facturas)
--   SET NULL:  Consultorios <- Citas   (la cita se queda sin consultorio)

IF DB_ID(N'DemoClinica') IS NOT NULL
    THROW 50000, N'La base DemoClinica ya existe. Este script se corre una sola vez.', 1;
GO
CREATE DATABASE DemoClinica;
GO
USE DemoClinica;
GO

CREATE TABLE Consultorios (
    ConsultorioId int PRIMARY KEY,
    Nombre nvarchar(50) NOT NULL
);

CREATE TABLE Pacientes (
    PacienteId int PRIMARY KEY,
    Nombre nvarchar(100) NOT NULL
);

CREATE TABLE Citas (
    CitaId int PRIMARY KEY,
    PacienteId int NOT NULL
        CONSTRAINT FK_Citas_Pacientes REFERENCES Pacientes (PacienteId) ON DELETE CASCADE,
    ConsultorioId int NULL
        CONSTRAINT FK_Citas_Consultorios REFERENCES Consultorios (ConsultorioId) ON DELETE SET NULL,
    Fecha datetime2(0) NOT NULL
);

CREATE TABLE Notas (
    NotaId int PRIMARY KEY,
    CitaId int NOT NULL
        CONSTRAINT FK_Notas_Citas REFERENCES Citas (CitaId) ON DELETE CASCADE,
    Texto nvarchar(200) NOT NULL
);

CREATE TABLE Facturas (
    FacturaId int PRIMARY KEY,
    PacienteId int NOT NULL
        CONSTRAINT FK_Facturas_Pacientes REFERENCES Pacientes (PacienteId),
    Total decimal(10, 2) NOT NULL
);

INSERT Consultorios VALUES (1, N'Consultorio A'), (2, N'Consultorio B');

INSERT Pacientes VALUES (1, N'Ana Prueba'), (2, N'Luis Ejemplo'), (3, N'Marta Inventada');

INSERT Citas VALUES
    (10, 1, 1, '2027-01-10T09:00:00'), (11, 1, 1, '2027-01-17T09:00:00'), (12, 1, 2, '2027-01-24T09:00:00'),
    (13, 2, 1, '2027-01-11T10:00:00'), (14, 2, 2, '2027-01-18T10:00:00'),
    (15, 3, 2, '2027-01-12T11:00:00');

INSERT Notas VALUES
    (100, 10, N'Control general'), (101, 10, N'Pedir análisis'), (102, 11, N'Resultados normales'),
    (103, 12, N'Alta'), (104, 13, N'Primera visita'), (105, 15, N'Seguimiento');

INSERT Facturas VALUES (1000, 2, 350.00), (1001, 2, 120.50);
GO

PRINT N'DemoClinica creada.';
