## Confidencialidad — este repo es público

**Regla permanente (pedido explícito, 2026-11-30): nada de información de proyectos/clientes
consumidores puede quedar en el repo de GitHub** (`github.com/ferchiola/Data.AseClient`, público) —
ni en código, ni en comentarios, ni en docs, ni en mensajes de commit. Una IP interna de LAN quedó acá
en `docs/protocol-notes.md` (detectada y reescrita del historial el 2026-11-30, misma auditoría que
encontró casos similares en `EntityFrameworkCore.Ase`, `AseClient` y `SQLProxy`). Antes de commitear,
repasar el diff buscando nombres de proyectos/clientes reales, IPs/hostnames internos, o credenciales
— la lista de candidatos de nombres a evitar está en `projects/` del `CLAUDE.md` raíz del contenedor,
no acá. Si un dato así ya quedó pusheado, avisar al usuario y preguntar antes de reescribir+forzar el
historial (destructivo sobre un repo compartido).

## Prompt

Quiero que implementes desde cero un driver ADO.NET para SAP Sybase ASE en C#, llamado **Chiola.Data.AseClient**, que implemente el protocolo TDS (Tabular Data Stream) versión 5.0 de forma 100% managed, sin dependencias de librerías nativas de Sybase (no COM, no libsybdb, no FreeTDS).

### Contexto y motivación

Ya existe una librería open source similar (`AdoNetCore.AseClient`, de DataAction) que cubre este mismo caso de uso, pero tiene problemas conocidos que quiero evitar desde el diseño:

1. **Manejo de tipos de datos incompleto**: no soporta bien GUID/UUID nativo (lo convierte a Binary), no soporta DateTimeOffset/DateTime2 (aceptable, porque ASE tampoco los soporta nativamente), ignora el componente de tiempo en ciertos casos, no soporta Xml ni Object.
2. **Connection pooling con leaks**: si el login TCP/TDS se completa pero un comando posterior falla (DB offline, en modo LOAD DATABASE, DB inexistente), la conexión no vuelve limpiamente al pool y el pool se agota.
3. **Estado de conexión inconsistente tras excepciones**: si `Open()` lanza una excepción, el estado debería volver a `Closed`, no quedar en `Connecting` indefinidamente (rompe compatibilidad con Dapper y otros micro-ORMs que verifican el estado).
4. **Falta de `ClearPools()` estático** equivalente al del driver oficial de SAP.
5. **Dispose() no hace un logout limpio del protocolo**: cierra el stream/socket TCP directamente sin enviar el paquete de logout TDS correspondiente antes, lo cual el servidor Sybase interpreta como una desconexión anómala (genera ruido en el errorlog del servidor y puede retrasar la liberación de recursos del lado servidor).
6. **Tokens TDS no manejados causando crashes** (por ejemplo, hubo un caso histórico con `TDS_ORDERBY` no soportado).
7. **Manejo incorrecto del encoding CP850 en Windows**: el charset por defecto de muchos servidores Sybase ASE (especialmente instalaciones legacy) es `cp850` (DOS Latin-1), y en .NET, `Encoding.GetEncoding(850)` requiere registrar el proveedor de encodings legacy (`System.Text.Encoding.CodePages`) porque no está disponible por defecto en .NET Core/.NET 5+. Esto rompe silenciosamente el manejo de acentos, caracteres especiales (ñ, á, é, etc.) y símbolos de moneda en columnas char/varchar cuando el cliente corre en Windows con configuración regional distinta a la del servidor, o directamente lanza `NotSupportedException` si no se registró el proveedor. Quiero que este problema se resuelva de raíz, no como parche.

Quiero que el diseño de esta librería evite explícitamente estos problemas desde el principio.

### Requisitos funcionales

1. **Implementación completa del protocolo TDS 5.0** (no un subconjunto mínimo):
   - Secuencia de login completa (incluyendo capacidades/`TDS_CAPABILITY`, autenticación básica usuario/contraseña).
   - Manejo correcto y explícito de **login/logout**: `Open()` debe completar el handshake, y `Close()`/`Dispose()` deben enviar el paquete de logout correspondiente ANTES de cerrar el `NetworkStream`/socket TCP, esperando confirmación cuando el protocolo lo permita.
   - Parsing de todos los tokens de respuesta relevantes documentados (result sets, mensajes de error/info del servidor, `DONE`/`DONE_PROC`/`DONE_INPROC`, `RETURNSTATUS`, `ORDERBY`, parámetros de salida de stored procedures, etc.) — no fallar silenciosamente ni crashear ante tokens no reconocidos; loguearlos y continuar si es seguro hacerlo.
   - Soporte de tipos de datos nativos de Sybase ASE con mapeo correcto a tipos .NET: enteros, decimal/numeric, money/smallmoney, char/varchar/text, binary/varbinary/image, datetime/smalldatetime, bit, float/real. Para GUID/UUID (no nativo en ASE) documentar explícitamente que se mapea a binary(16), sin pretender que es un tipo nativo.
   - Soporte de stored procedures (RPC) con parámetros de entrada y salida.
   - Soporte de transacciones (BEGIN/COMMIT/ROLLBACK TRAN).
   - Bulk copy (BCP) — al menos un MVP funcional, documentando claramente si queda para una segunda etapa.

2. **Manejo correcto de encodings/charset, con foco en `cp850`**:
   - Durante el login TDS, leer el charset que reporta el servidor Sybase (o el que se configure explícitamente en el connection string) y usarlo consistentemente para toda la sesión al codificar/decodificar columnas char/varchar/text.
   - Registrar automáticamente el proveedor de encodings legacy (`System.Text.Encoding.CodePages`) internamente al inicializar la librería, para que `cp850` (y otros code pages DOS/Windows legacy que use Sybase) funcionen out-of-the-box en .NET Core/.NET 5+ sin que el usuario final tenga que hacer `Encoding.RegisterProvider(CodePagesEncodingProvider.Instance)` manualmente ni agregar esa dependencia por su cuenta.
   - Mapear correctamente el código de charset que manda el servidor (nombre tipo `cp850`, `iso_1`, `utf8`, etc.) al `Encoding` correspondiente de .NET, con un mapa explícito y extensible (no asumir que el nombre del charset de Sybase coincide 1:1 con el nombre de encoding de .NET).
   - Agregar un parámetro de connection string explícito para forzar un charset si el detectado automáticamente no es el deseado (ej. `Charset=cp850`), y documentar claramente el comportamiento por defecto si no se especifica.
   - Tests que verifiquen el roundtrip correcto de caracteres especiales (ñ, á, é, ü, símbolos de moneda) tanto en Windows como en Linux, comparando explícitamente contra el comportamiento cuando el proveedor de code pages no está registrado, para evitar regresiones.

3. **Connection pooling robusto**:
   - Diseñar el pool para que cualquier fallo durante la inicialización posterior al login (ChangeDatabase, SetTextSize, etc.) devuelva la conexión correctamente al pool o la descarte y la reemplace, sin fugarla.
   - Todo el código que interactúa con una conexión recién reservada del pool debe estar envuelto en try/catch con liberación garantizada (usar `try/finally` o el patrón `using` internamente).
   - Estado de conexión (`ConnectionState`) siempre coherente: cualquier excepción durante `Open()` debe dejar el estado en `Closed`, nunca colgado en `Connecting` o `Broken` sin salida.
   - Implementar `AseConnection.ClearPools()` estático y `ClearPool(AseConnection)` de instancia, con paridad funcional al driver oficial de SAP.
   - Tests específicos que simulen: DB inexistente, servidor en modo LOAD DATABASE, timeout de red durante el login, y verifiquen que el pool no se degrada tras estos escenarios repetidos.

4. **Dispose/Close correctos**:
   - `Dispose()`/`Close()` deben, en este orden: (a) si hay una transacción abierta sin commit/rollback explícito, hacer rollback; (b) enviar el paquete de logout TDS; (c) esperar la confirmación del servidor si el protocolo lo requiere, con un timeout corto; (d) recién ahí cerrar el stream/socket.
   - Esto debe verificarse con un test de integración que confirme (via logs del servidor Sybase o un mock de servidor TDS) que no aparecen mensajes de desconexión anómala.

5. **API pública ADO.NET estándar**: `DbConnection`, `DbCommand`, `DbDataReader`, `DbTransaction`, `DbParameter`, con nombres `AseConnection`, `AseCommand`, `AseDataReader`, `AseTransaction`, `AseParameter`, `AseDataAdapter`, buscando paridad de superficie de API con `Sybase.Data.AseClient` para facilitar migraciones (drop-in replacement donde sea razonable).

### Requisitos no funcionales

- **Sin dependencias externas de terceros** en el core del protocolo (ni FreeTDS, ni librerías nativas, ni paquetes NuGet más allá de lo estrictamente necesario del BCL).
- Target: **.NET Standard 2.0 o .NET 8** (definime cuál preferís si tenés preferencia; si no, proponé el más razonable para maximizar compatibilidad sin sacrificar rendimiento).
- Cross-platform: debe funcionar en Windows, Linux y contenedores Docker (nada de dependencias de Windows/COM).
- Namespace raíz: `Chiola.Data.AseClient`. El core del protocolo TDS debe vivir en un namespace/proyecto separado (`Chiola.Tds` o similar) para poder reutilizarlo si en el futuro se agrega soporte a TDS 7.x (SQL Server) u otras variantes.
- Logging configurable (interfaz simple tipo `ILogger` o Microsoft.Extensions.Logging opcional, sin forzar la dependencia si no se usa).
- Cobertura de tests: unitarios para el parsing de tokens TDS (con paquetes capturados/fixtures binarios), e integración contra un servidor Sybase ASE real o un mock de servidor TDS si no hay uno disponible en el entorno de desarrollo.

### Estructura de proyecto sugerida

```
Chiola.Data.AseClient.sln
├── src/
│   ├── Chiola.Tds/                    # Protocolo TDS puro, sin ADO.NET
│   │   ├── Protocol/                  # Tokens, tipos, login, logout
│   │   ├── Network/                   # Manejo de streams/sockets
│   │   └── Chiola.Tds.csproj
│   └── Chiola.Data.AseClient/         # Capa ADO.NET pública
│       ├── AseConnection.cs
│       ├── AseCommand.cs
│       ├── AseDataReader.cs
│       ├── AseTransaction.cs
│       ├── AseParameter.cs
│       ├── Internal/
│       │   ├── ConnectionPool.cs
│       │   └── ConnectionPoolManager.cs
│       └── Chiola.Data.AseClient.csproj
├── tests/
│   ├── Chiola.Tds.Tests/
│   └── Chiola.Data.AseClient.Tests/
└── docs/
    └── protocol-notes.md              # Notas de implementación del protocolo, referencias
```

### Punto de partida

1. Empezá por el core del protocolo (`Chiola.Tds`): estructuras de login, tokens de respuesta básicos, y el ciclo login → query simple → parseo de result set → logout, probado contra un servidor Sybase ASE de test.
2. Una vez que el ciclo básico funciona end-to-end, construí la capa ADO.NET encima.
3. Dejá el pooling y las optimizaciones de robustez (los 6 puntos de "problemas a evitar" de arriba) para una vez que el camino feliz esté sólido, pero con tests que los cubran desde el principio para no repetir los mismos bugs.

Documentá en `docs/protocol-notes.md` cualquier decisión de diseño relevante y cualquier ambigüedad de la especificación de TDS 5.0 que hayas tenido que resolver por prueba y error, para que quede como referencia.

