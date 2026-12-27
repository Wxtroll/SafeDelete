# SafeDelete

Herramienta de terminal que **simula un `DELETE` en una copia de la base de SQL Server** y muestra qué pasaría: cuántas filas se borran en cada tabla, cuáles se modifican y qué relación lo bloquea. Los datos reales no se tocan.

**Tecnologías:** C# y .NET 10, SQL Server 2022, Microsoft.Data.SqlClient, ScriptDom (el analizador oficial de T-SQL), xUnit y Docker.

## El problema

Antes de borrar datos en una base con muchas relaciones, cuesta saber qué va a pasar:

- Una relación `ON DELETE CASCADE` puede borrar filas en tablas que ni mencionaste.
- Una relación sin acción (`NO ACTION`) hace fallar el `DELETE`, y no queda claro por qué.
- Un `DELETE` sin `WHERE` borra la tabla completa.

SafeDelete responde **"¿qué pasaría si ejecuto esto?"** sin ningún riesgo para la base original.

## Ejemplos

Con la base de ejemplo `DemoClinica` (incluida en `scripts/demo.sql`):

**Borrado en cascada.** Al borrar un paciente se borran también sus citas y las notas de esas citas:

```
$ safedelete "DELETE FROM Pacientes WHERE PacienteId = 1"
Base:  DemoClinica
Tabla: dbo.Pacientes
Instrucción válida.
Creando copia de la base...
Copia: SafeDelete_<guid>

Tabla               Antes     Después    Borradas  Modificadas
dbo.Pacientes           3           2           1            0
dbo.Citas               6           3           3            0
dbo.Facturas            2           2           0            0
dbo.Notas               6           2           4            0

Filas borradas: 8. Filas modificadas por SET NULL: 0.
Todo se deshizo con ROLLBACK.
Copia y respaldo eliminados.
```

**Bloqueado por una relación.** El paciente 2 tiene facturas, y la relación no permite borrarlo:

```
$ safedelete "DELETE FROM Pacientes WHERE PacienteId = 2"
...
BLOQUEADO: una relación impide el DELETE. No se borraría nada.
Relación: FK_Facturas_Pacientes  (dbo.Facturas.PacienteId -> dbo.Pacientes.PacienteId, NoAction)
Filas que lo impiden: 2 en dbo.Facturas
Copia y respaldo eliminados.
```

**`SET NULL`.** Las citas no se borran: se quedan sin consultorio.

```
$ safedelete "DELETE FROM Consultorios WHERE ConsultorioId = 1"
...
Tabla                  Antes     Después    Borradas  Modificadas
dbo.Consultorios           2           1           1            0
dbo.Citas                  6           6           0            3
dbo.Notas                  6           6           0            0
```

**Entradas rechazadas** antes de conectarse:

```
$ safedelete "UPDATE Pacientes SET Nombre = 'X'"
Instrucción rechazada: Solo se permite DELETE. Se recibió: UPDATE.

$ safedelete "DELETE FROM DemoClinica.dbo.Pacientes WHERE PacienteId = 1"
Instrucción rechazada: No se permiten nombres con base o servidor (DemoClinica.dbo.Pacientes): saldrían de la copia.
```

Si falta el `WHERE`, se muestra una advertencia:
`ADVERTENCIA: el DELETE no tiene WHERE. Afectaría todas las filas de dbo.Notas.`

## Cómo funciona

1. **Validar.** ScriptDom analiza la instrucción: debe ser un solo `DELETE` y no puede mencionar otra base ni otro servidor, en ninguna parte (tampoco en subconsultas, `OUTPUT INTO`, `OPENQUERY`, etc.).
2. **Copiar.** `BACKUP ... WITH COPY_ONLY` de la base original y `RESTORE` con un nombre único, `SafeDelete_<guid>`.
3. **Revisar triggers.** Se avisa de los triggers de las tablas afectadas. Si alguno menciona otra base o servidor, usa SQL dinámico o está cifrado, se aborta.
4. **Simular.** Se cuentan las filas de la tabla y de todas las que dependen de ella. Después, dentro de una transacción, se ejecuta el `DELETE`, se vuelve a contar y se hace `ROLLBACK`.
5. **Limpiar.** La copia y el archivo de respaldo se borran siempre: también si hay un error o si el usuario presiona Ctrl+C.

## Reglas de seguridad

- Contra la base original solo se lee y se hace `BACKUP ... WITH COPY_ONLY`. El `DELETE` **nunca** se ejecuta ahí. `COPY_ONLY` hace que el respaldo no altere los respaldos normales de la base.
- Justo antes del `DELETE`, en el mismo lote, se comprueba con `DB_NAME()` que la conexión está en la copia. Si no, se aborta.
- El `DELETE` corre dentro de una transacción que termina siempre en `ROLLBACK`, incluso en la copia.
- Solo se borra una base que empiece con `SafeDelete_` **y** que haya creado esa misma ejecución. Antes de restaurar se comprueba que no exista ya una base con ese nombre.
- Los nombres y rutas van como parámetros (`sp_executesql`, `QUOTENAME`), nunca pegados en el texto del SQL.
- La cadena de conexión se lee de la variable de entorno `SAFEDELETE_CONNECTION`; no se guarda en ningún archivo del proyecto.

## Instalación desde cero

Necesitas **.NET SDK 10** y **Docker** con Docker Compose.

**1. Clonar el proyecto**

```bash
git clone https://github.com/Wxtroll/SafeDelete.git
cd SafeDelete
```

**2. Crear el archivo `.env` con la clave de SQL Server**

```bash
cp .env.example .env
```

Abre `.env` y cambia la clave. SQL Server exige al menos 8 caracteres con mayúscula, minúscula, número y símbolo. El archivo `.env` no se sube a Git.

**3. Levantar SQL Server**

```bash
docker compose up -d
```

Queda en `localhost`, puerto **1434** (para no chocar con otro SQL Server en el 1433), y solo es accesible desde tu equipo. Tarda unos segundos en arrancar.

**4. Crear la base de ejemplo**

```bash
docker compose exec -T sqlserver sh -c '/opt/mssql-tools18/bin/sqlcmd -S localhost -U sa -P "$MSSQL_SA_PASSWORD" -C -I -b' < scripts/demo.sql
```

Debe terminar con `DemoClinica creada.` Si dice que no puede conectarse, espera unos segundos más y repite.

**5. Definir la conexión.** El comando lee la clave del `.env`, para que no tengas que escribirla.

En Bash o Zsh:

```bash
export SAFEDELETE_CONNECTION="Server=localhost,1434;Database=DemoClinica;User Id=sa;Password=$(sed -n 's/^SA_PASSWORD=//p' .env);TrustServerCertificate=True"
```

En Fish:

```fish
set -x SAFEDELETE_CONNECTION "Server=localhost,1434;Database=DemoClinica;User Id=sa;Password="(string replace -rf '^SA_PASSWORD=' '' < .env)";TrustServerCertificate=True"
```

`TrustServerCertificate=True` es para el SQL Server local de Docker, que usa un certificado propio. No lo uses contra un servidor real.

**6. Probar**

```bash
dotnet run --project src/SafeDelete.Cli -- "DELETE FROM Pacientes WHERE PacienteId = 1"
```

Para usarlo con otra base, cambia `Database=` en la cadena de conexión. El usuario necesita permiso para `BACKUP DATABASE` y para crear bases (`RESTORE`).

## Códigos de salida

| Código | Significado |
|---|---|
| `0` | Se podría borrar. La tabla muestra qué pasaría. |
| `1` | Error: instrucción rechazada, problema de conexión, trigger inseguro o cancelado. |
| `2` | Bloqueado por una relación. |

Sirven para usar SafeDelete en un script, por ejemplo antes de un `DELETE` real.

## Pruebas

```bash
dotnet test
```

Sin más configuración corren las pruebas que no necesitan SQL Server (validación, recorrido de relaciones y CLI). Para correr también las de integración, define `SAFEDELETE_TEST_SQL` con una cadena a un SQL Server **de pruebas**. Cada prueba crea su propia base desechable y la borra al terminar.

```bash
export SAFEDELETE_TEST_SQL="Server=localhost,1434;Database=master;User Id=sa;Password=$(sed -n 's/^SA_PASSWORD=//p' .env);TrustServerCertificate=True"
```

```bash
dotnet test
```

Hay 54 pruebas. Entre otras, comprueban:

- Borrado en cascada, bloqueo por `NO ACTION` y filas modificadas por `SET NULL`.
- Relaciones circulares y tablas que se apuntan a sí mismas.
- Rechazo de `UPDATE`, de dos instrucciones y de nombres con base o servidor.
- Que la copia se borra aunque haya un error, una cancelación o un `RESTORE` cortado a la mitad.
- Que la base original queda igual.

## Estructura

```
SafeDelete/
  src/SafeDelete.Core/     lógica: validación, copia, recorrido de relaciones y simulación
  src/SafeDelete.Cli/      la terminal
  tests/SafeDelete.Tests/  pruebas con xUnit
  scripts/demo.sql         base de ejemplo con datos inventados
  docker-compose.yml       SQL Server local
```

## Limitaciones

- Solo acepta la forma `DELETE FROM Tabla WHERE ...`. Se rechazan `DELETE ... FROM/JOIN` y `WITH`, porque ahí el destino puede ser un alias o una CTE y no sería seguro saber qué tabla se borra.
- `ON DELETE SET DEFAULT` se muestra como aviso, sin contar las filas modificadas.
- Si el bloqueo ocurre más abajo de una cascada (A → B en cascada, B → C sin acción), se muestra la relación pero no cuántas filas lo impiden.
- Si un trigger modifica tablas que no dependen de la tabla borrada, esos cambios no aparecen en la tabla de resultados (aunque también se deshacen).
- El archivo de respaldo se borra con `xp_delete_files`, que existe en SQL Server pero Microsoft no documenta oficialmente.
- Necesita espacio en el servidor para el respaldo y la copia, y tarda más cuanto más grande es la base.
- Si el proceso se cierra a la fuerza (`kill -9`), la copia y el respaldo pueden quedar en el servidor. Se reconocen por el prefijo `SafeDelete_`.

## Qué hice yo

Hice este proyecto con ayuda de IA (Claude), y lo digo abiertamente.

- Definí la idea, las reglas de seguridad y el plan por días.
- Escribí la consulta SQL que lee las relaciones (`sys.foreign_keys` y `sys.foreign_key_columns`) y el recorrido de tablas dependientes que evita los ciclos (con una cola y un `HashSet`).
- Revisé y aprobé cada diseño antes de que se escribiera el código, e hice cada commit.
- Probé a mano la cancelación con Ctrl+C sobre una base grande. Esas pruebas encontraron dos errores: un mensaje falso de "permisos" y archivos que quedaban en el servidor si se cortaba el `RESTORE`. Los dos quedaron cubiertos después con pruebas automáticas.

El resto del código lo escribió la IA, y lo estoy repasando parte por parte hasta poder explicarlo.
