# Notas de implementación del protocolo TDS 5.0

Decisiones de diseño y ambigüedades de la especificación TDS 5.0 resueltas por prueba y error contra
el servidor de test real (SAP ASE 16.1.0, `SERVER_ASE:5000`). Se actualiza en cada fase del plan, no
solo al final.

## Framing de paquetes físicos (Fase A1)

Header de 8 bytes por paquete físico: `Type`(1) `Status`(1) `Length`(2, big-endian, incluye el
header) `Channel`(2, sin usar por el cliente, 0) `PacketID`(1, secuencial arrancando en 1 dentro de
un mismo mensaje lógico) `Window`(1, sin usar, 0). El campo `Length` del header va en big-endian
(network byte order).

**Corrección (Fase A3)**: la asunción original acá — "el resto del payload va en little-endian" — era
incorrecta y quedó desmentida por evidencia real. Lo que en verdad se confirmó contra ASE 16.1:
los campos que el *cliente* manda en el login (`major_version`/`minor_version` del login packet) van
en little-endian (confirmado contra jTDS), pero **todo lo que manda el *servidor* en tokens de
respuesta** (longitudes, valores de fila, msgNumber de EED, etc.) va en **big-endian** — ver el
detalle en "Ciclo de query básico (Fase A3)" y "Login handshake (Fase A2)" más abajo. No es una regla
única y simple ("payload = little-endian") sino que depende de la dirección/tipo de campo.

`BufferStatus.EndOfMessage` marca el último paquete físico de un mensaje lógico. Un mensaje vacío
(ej. logout) igual produce exactamente un paquete físico — solo header, `Length=8`, sin payload — no
se puede evitar completamente el envío de un paquete.

Un campo puede spannear dos paquetes físicos (ej. un `int32` con 2 bytes en un paquete y 2 en el
siguiente) — `TdsPacketReader` lo maneja acumulando bytes no consumidos entre llamadas a
`FillBufferAsync`, nunca asumiendo que un campo cabe entero en el buffer del paquete físico actual.

Conectividad confirmada contra `SERVER_ASE:5000` (TCP crudo, sin handshake TDS todavía) — ver
`TdsSocketTests.ConnectAsync_ToRealAseServer_Succeeds`.

## Login handshake (Fase A2)

### Layout del paquete TDS_LOGIN

Verificado campo por campo contra la documentación de FreeTDS (`freetds.org/tds.html`, sección "TDS
4.2 & 5.0 Login Packet") — offsets absolutos (incluyendo el header de 8 bytes) confirmados uno por
uno hasta el offset 597 (`magic10[25]`, la última región documentada, aunque incluso los propios
mantenedores de FreeTDS no saben qué es). Cuerpo total = 589 bytes: `host_name[30]+len`,
`user_name[30]+len`, `password[30]+len`, `host_process[30]+len` (PID del cliente como string), 6
bytes sin documentar, `bulk_copy`(1, en 0 — sin soporte hasta Fase D), 9 bytes sin documentar,
`app_name[30]+len`, `server_name[30]+len`, 1 byte sin documentar, campos de "password2"/remote
password sin usar (253 bytes, todo en 0 — no implementamos login con password extendida),
`major_version`/`minor_version` (TDS 5.0 → `5`/`0`, INT16 little-endian — confirmado: los 4 bytes que
manda un driver real (`jTDS`) para esto son literalmente `05 00 00 00`), `library_name[10]`
("Chiola.Tds", coincide justo en el ancho del campo), versión del driver, 3 bytes sin documentar,
`language[30]+len`, varios campos de seguridad sin usar (login sin encriptar), `char_set[30]+len`
(se deja vacío a propósito — ver charset resolution abajo), un único byte "magic" con valor
**conocido** = 1 (el resto de los "magic" son 0, sin documentar ni por FreeTDS), `block_size[6]`
(packet size en texto ASCII, ej. `"512"`) `+len`, y 25 bytes finales sin documentar.

El patrón "dato de ancho fijo, después 1 byte con la longitud real" (no al revés) se repite en todos
los campos de texto del login — confirmado, no es un error de lectura de la doc.

### TDS_CAPABILITY embebido al final del login

No documentado en detalle por FreeTDS (sección marcada "TODO" en su propia página). Se usan los
mismos 24 bytes (token `0xE2` + `UInt16LE(24)` + bloque request de 12 bytes + bloque response de 12
bytes) que manda `jTDS` (driver JDBC maduro, con años de uso real contra Sybase) — bytes
"conservadores y ampliamente compatibles" cuyo significado bit a bit no está públicamente
documentado, pero cuya interoperabilidad está probada en producción por otro driver independiente.
Se envía en el mismo mensaje lógico que el login (mismo buffer type `Login`), no como buffer
separado — así lo hace el fork `AdoNetCore.AseClient` (confirmado contra ASE real en su propia suite
de tests); `jTDS` en cambio lo manda como paquete separado — si en algún momento el capability
embebido da problemas contra otro server ASE, esta es la alternativa a probar primero.

### Confirmado end-to-end contra `SERVER_ASE:5000`

Login con `sa`/`Password` exitoso, logout limpio, y rechazo correcto (`TdsLoginException`) con
password incorrecta — ver `LoginLogoutTests`. Ciclo abrir/cerrar x5 sin degradación.

## Charset resolution (Fase A2)

Se deja el campo `char_set` del login vacío a propósito — el servidor confirma su charset real vía
`TDS_ENVCHANGE` en la respuesta, en vez de asumir uno de antemano. Contra `SERVER_ASE` real, el
servidor reporta `cp850` (old=new="cp850", ver más abajo) — coincide con lo ya documentado en
`EntityFrameworkCore.Ase/DECISIONS.md` para esta misma instancia.

`CharsetMap` registra `CodePagesEncodingProvider` en un constructor estático — el consumidor de
`Chiola.Data.AseClient` nunca necesita llamar `Encoding.RegisterProvider` a mano. Mapeo explícito
`cp850`→`IBM850` (el nombre de charset que declara Sybase no coincide 1:1 con el nombre de encoding
de .NET — confirmado: `Encoding.GetEncoding("cp850")` literal también existe y funciona, pero
`IBM850` es el nombre "canónico" del code page en .NET, se usa ese).

## Layout de tokens de respuesta "clásicos" — patrón reservado+longitud (Fase A2)

**Hallazgo no documentado por FreeTDS, reconstruido por prueba y error con un dump de bytes crudos
contra `SERVER_ASE` real** (ver diagnóstico ad-hoc, ya removido del repo): tanto `TDS_ENVCHANGE`
(`0xE3`) como `TDS_LOGINACK` (`0xAD`) tienen el mismo patrón inmediatamente después del byte de
token: **2 bytes sin identificar** (valor variable, no parecen checksum ni contador — quedan como
reservados) seguidos de un campo de **longitud de 2 bytes en BIG-ENDIAN** — a diferencia del resto
del payload, que es little-endian. Esa longitud cubre *exactamente* los bytes que siguen para ese
token (confirmado dos veces contra `ENVCHANGE` real: longitud=13 para el cambio de charset,
longitud=6 para el cambio de packet size; y una vez contra `LOGINACK`: longitud=13 coincide exacto
con `ack(1)+version(4)+nameLen(1)+name(3)+serverVersion(4)`).

`TDS_ENVCHANGE` real observado para el charset: `envType=0x03`, `old="cp850"`, `new="cp850"` (ambos
iguales — el servidor no reporta un charset "anterior" distinto, ya que el campo de login se dejó
vacío). Para packet size: `envType=0x04`, `old="512"`, `new=""` (vacío).

`TDS_LOGINACK` real observado: `ack=5` (éxito, TDS 5.0), `version={5,0,0,0}` (coincide con lo
enviado), `serverName="ASE"`, `serverVersion` 4 bytes crudos (sin decodificar todavía, no bloquea
nada funcional).

**`TDS_EED` (`0xE5`) NO sigue el mismo patrón limpio** — se reconstruyó por conteo de bytes exacto
contra un mensaje informativo real ("Changed client character set setting to 'cp850'.", severity=0,
servidor="DESKTOP"): `msgNumber`(4, **big-endian**) + `state`(1) + `severity`(1) + 4 bytes sin
identificar + `sqlStateLength`(1)+`sqlState` (visto: `"ZZZZZ"`, probablemente un placeholder/default
de Sybase cuando no aplica un SQL state real) + 8 bytes sin identificar + `msgLength`(1, ojo: **1
byte, no 2** como sugiere la documentación genérica de FreeTDS — esa tabla mezcla variantes TDS7)
+`message` + `serverLength`(1)+`serverName` + `procLength`(1)+`procName` + `lineNumber`(4,
big-endian). Las dos regiones de 4 y 8 bytes sin identificar están contadas para que el total cuadre
exacto contra la muestra real (0 bytes sobrantes), pero su significado queda pendiente — revisar
cuando aparezcan muestras de errores reales (severity > 10), algo que va a pasar solo con los tests
de caos de la Fase C3 (DB inexistente, etc.) o con errores de query en A3.

**`TDS_DONE`/`DONEPROC`/`DONEINPROC` (`0xFD`/`0xFE`/`0xFF`) quedan sin verificar del todo**: se
implementó como cuerpo fijo de 8 bytes (`status`+`curcmd`+`rowcount`, little-endian, sin prefijo de
longitud — consistente con la documentación general de TDS) y el login funciona end-to-end con esta
asunción, pero los valores concretos observados en el dump no permiten confirmar con certeza la
endianness ni el layout exacto de `rowcount` (la muestra real de login no tiene una `rowcount`
"obviamente correcta" contra la cual contrastar — son todos ceros o valores no interpretables a
simple vista). Se decidió no bloquear la Fase A2 por esto: ninguno de sus tests depende de leer
`DONE` con precisión, cada test abre una conexión nueva. **Pendiente para la Fase A3**: verificar
`DONE` contra un `SELECT` con `rowcount` conocido (ej. una tabla con exactamente 1 fila), que va a
permitir determinar la endianness sin ambigüedad.

## Ciclo de query básico (Fase A3)

### `TDS_BUF_LANGUAGE` (buffer type 0x01, no token)

El SQL crudo se manda como cuerpo directo de un buffer tipo `Language` — sin ningún token wrapper
(nada de `TDS_LANGUAGE` como token dentro de un buffer `Normal`). Confirmado contra ASE 16.1 real con
`SELECT 1`, `SELECT 'hello'`, `SELECT @@version` y una query multi-columna.

### `TDS_ROWFMT` (0xEE) — no 0x61/ROWFMT2

El token que realmente manda ASE 16.1 para describir las columnas de un result set es `0xEE`, no
`0x61` (que cierta documentación genérica llama "ROWFMT2"). Layout reconstruido con un dump de bytes
crudos contrastando 3 queries reales (1 columna int4, 1 columna varchar, 3 columnas mixtas
int4/varchar/decimal):

```
reservado(2) + length(2,BE) + sinIdentificar(2, siempre 0) + columnCount(2,BE)
  + por columna: status(2,BE) + usertype(4,BE) + type(1) + cola-según-tipo
```

`length` cubre desde `columnCount` en adelante (SIN contar los 2 bytes "sin identificar" previos) —
mismo patrón reservado+length que ENVCHANGE/LOGINACK, pero acá el offset exacto donde arranca costó
un par de intentos (el primer intento asumía que `length` cubría TODO lo que sigue al campo mismo,
y siempre daba 2 bytes de menos).

Cola según tipo de columna (todas terminan con `localeInfoLength(1)+locale bytes`, visto siempre en
0 — sin columnas con collation explícita probadas todavía):
- Tipos de ancho fijo (`Int4`): sin campo extra antes del locale info.
- Tipos de ancho variable (`VarChar`): `maxLength(1)` antes del locale info.
- `Decimal`/`Numeric`: `storageLength(1)+precision(1)+scale(1)` antes del locale info.

Ninguna columna trajo nombre en las muestras probadas (son expresiones sin alias) — el layout con
nombre de columna real (`SELECT col FROM tabla`) queda para cuando se pruebe contra una tabla real
en la Fase A4.

### `TDS_CONTROL` (0xAE)

Aparece siempre entre `ROWFMT` y la primera fila. Mismo patrón reservado(2)+length(2,BE); contenido
visto siempre en cero, 1 byte por columna (probable bitmap de flags por columna, sin confirmar).

### `TDS_ROW` (0xD1) — valores en **big-endian**

Sin prefijo de longitud propio (a diferencia de los tokens anteriores) — se leen directo los valores,
uno por columna, según el formato ya establecido por `ROWFMT`. Confirmado: los valores numéricos
(`Int4`) van en big-endian, igual que las longitudes de los demás tokens — **no** little-endian como
asumía la nota de framing de la Fase A1 para "el resto del payload". Esa nota quedó desactualizada:
la asimetría real es "el header del paquete físico Y los valores/longitudes de los tokens de
respuesta van en big-endian; lo único que se confirmó en little-endian son los campos que el
*cliente* manda en el login" (major_version/minor_version, verificados contra jTDS).

`VarChar` en una fila: `length(1)+bytes` (charset-aware, se decodifica con el encoding ya resuelto).

`Decimal`/`Numeric` en una fila: `length(1, 0=NULL)+sign(1, 0=positivo)+magnitud big-endian
(length-1 bytes)`, escalado por `scale`. Confirmado con el valor real `3.5` (precision=2,scale=1,
magnitud=35). El caso negativo (`sign=1`) no se probó todavía — pendiente Fase A4.

### `TDS_DONE`/`DONEPROC`/`DONEINPROC` — corrección sobre lo documentado en Fase A2

Lo que en A2 había quedado como "sin verificar" ahora está confirmado, y **corrige** la primera
implementación: el cuerpo NO es un bloque de 8 bytes — son **dos bloques encadenados de 6 bytes**
(`status(2,BE)+curcmd(2,BE)+rowcount(2,BE)`, 12 bytes en total), confirmado con dos queries distintas
que devuelven exactamente 1 fila cada una (el rowcount del *segundo* bloque da `1` en ambas). Sin
este fix aparece un bug real: la respuesta de login dejaba 4 bytes sin leer al final (el bug ya
existía en A2, pero sus tests no lo exponían porque cada uno abre una conexión nueva) — recién se
manifestó en A3 al reusar la misma conexión para mandar una query después del login, corrompiendo la
lectura de la respuesta siguiente.

### Bug real encontrado y corregido: `TdsPacketReader.HasMoreDataAsync` quedaba "pegado" tras el primer mensaje

`HasMoreDataAsync` cortaba con `false` apenas veía `_eomReached=true`, sin intentar leer un paquete
físico nuevo — pero ese flag refleja el *último* paquete leído, que en una conexión reusada (login,
después una query, después otra) pertenece al mensaje lógico *anterior*. El resultado: la primera
query después del login siempre devolvía cero filas, sin ninguna excepción (el loop de
`ExecuteAsync` cortaba al toque pensando que no había nada más que leer). Fix: `HasMoreDataAsync`
ahora siempre intenta un `FillBufferAsync` nuevo cuando el buffer local está vacío, sin importar el
`_eomReached` previo — coherente con que TDS es estrictamente request/response (nunca hay overlap de
mensajes). De paso, `FillBufferAsync` se separó en "0 bytes en el primer intento de leer un header" =
señal legítima de fin de stream (ya no tira excepción) vs. "corte a mitad de un header o payload" =
error real de conexión rota.

### Contrato "nunca crashear ante token desconocido"

Implementado en `CatchAllToken` — asume que cualquier token no reconocido sigue el patrón
reservado(2)+length(2,BE)+contenido (el mismo que ENVCHANGE/LOGINACK/ROWFMT/CONTROL), lo salta y
loguea un warning vía `ITdsLogger` (interfaz mínima agregada en esta fase, se amplía en la Fase E).
No cubre tokens de tamaño fijo sin ese patrón (como DONE) — si apareciera uno nuevo de ese tipo sin
handler dedicado, no hay forma segura de adivinar cuántos bytes saltar, así que se prefiere fallar
explícito antes que desincronizar el stream en silencio.

## Matriz de tipos (Fase A4)

Confirmados empíricamente contra ASE 16.1 real (dumps de bytes crudos con `CAST`/`GETDATE()`/`SELECT
NULL`), con dos familias de formato de valor distintas (documentadas en la sección de Fase A3):
directo sin prefijo de longitud (literales/expresiones no nulables) vs. `length(1)+valor` (familia
"N"/nullable).

| Tipo SQL | Type byte | Ancho en wire | Formato de valor |
|---|---|---|---|
| `TINYINT` | `Int1`=0x30 | 1 byte | directo |
| `SMALLINT` | `Int2`=0x34 | **4 bytes** (no 2 — ver nota abajo) | directo |
| `INT` | `Int4`=0x38 | 4 bytes | directo |
| `BIGINT` | — (usa `Decimal`) | variable | ASE lo representa como `DECIMAL(20,0)`, no tiene type byte propio |
| `BIT` | `Bit`=0x32 | 1 byte | directo |
| `REAL` | `Real`=0x3B | 4 bytes | directo, IEEE754 single big-endian |
| `FLOAT` (sin precisión) | `Float8`=0x3E | 4 bytes (ver nota) | directo |
| `MONEY` | `Money`=0x3C | 4 bytes (ver nota) | directo |
| `SMALLMONEY` | `SmallMoney`=0x7A | 4 bytes | directo, int32 BE / 10000 |
| `DATETIME` | `DateTime`=0x3D | 4 bytes (ver nota) | directo, ver formato abajo |
| `SMALLDATETIME` | `SmallDateTime`=0x3A | 4 bytes | directo, `minutos(2,BE)+días desde 1900-01-01(2,BE)` |
| `CHAR`/`VARCHAR` | `Char`=0x2F / `VarChar`=0x27 | variable | `length(1)+bytes`, charset-aware |
| `BINARY`/`VARBINARY` | `Binary`=0x2D / `VarBinary`=0x25 | variable | `length(1)+bytes` |
| `NUMERIC` (sin precisión/escala explícita) | `Numeric`=0x6C | variable | `length(1,0=NULL)+sign(1)+magnitud BE` |
| `DECIMAL(p,s)` explícito | `Decimal`=0x6A | variable | mismo formato que `Numeric` — **type byte distinto para lo que en SQL es sinónimo**, confirmado con un bug real (ver abajo) |
| tipo desconocido en un `SELECT NULL` sin tabla | `IntN`=0x26 | variable | familia N genérica, `length(1,0=NULL)+valor` |

### Bug real encontrado y corregido: `DECIMAL(p,s)` explícito usa un type byte distinto de `NUMERIC`

Un literal sin precisión (`SELECT 1,'hello',3.5`) tipa como `Numeric`(0x6C); un `CAST(x AS
DECIMAL(5,1))` explícito tipa como `Decimal`(0x6A) — mismo formato de wire, pero mi primera
implementación solo reconocía 0x6C. El resultado real: `RowFormatToken` no leía los 3 bytes extra de
cola (`storageLength+precision+scale`) para 0x6A, desalineando el resto del parseo hasta explotar en
el dispatcher de tokens de nivel superior (`CatchAllToken`, con un "leer más allá del fin del mensaje"
en la query SIGUIENTE, no en la que lo causó — el desfase de bytes se arrastra). Fix: tratar `Decimal`
y `Numeric` como el mismo caso en todos lados (`RowFormatToken`, `RowToken`, mapeo a CLR).

### Ambigüedades sin resolver del todo (documentadas, no bloqueantes)

- **`SMALLINT` en 4 bytes, no 2**: confirmado por conteo exacto de longitud contra la muestra real
  (no es un error de lectura de mi parte) — el valor de un `CAST(x AS SMALLINT)` viaja en 4 bytes en
  el wire, igual que `INT`, a pesar de que el tipo declarado (`0x34`) es el "angosto". Implementado
  leyendo 4 bytes y angostando a `short` en el cliente. Hipótesis: ASE promueve constantes chicas a un
  ancho de wire común para expresiones/`CAST`, aunque el `ROWFMT` siga reportando el tipo original a
  efectos de metadata — **sin confirmar contra una columna real de una tabla** (no un literal), que
  podría comportarse distinto. Revisar en Fase B cuando se pruebe contra tablas reales.
- **`MONEY`, `FLOAT` (sin precisión) y `DATETIME` completo dan valores en cero/sospechosos**: los tres
  muestran un ancho de 4 bytes consistente y matemáticamente confirmado (igual método que validó todo
  el resto de la matriz), pero el VALOR decodificado no coincide con el literal ingresado — `MONEY`
  con `19.99` da 0, `FLOAT` con `1.5` da 0, `DATETIME` con una hora explícita (`10:30:00`, probado
  también con `GETDATE()` en vivo, sin parseo de string de por medio) siempre da minutos=0. La
  interpretación más plausible es un problema de parseo/evaluación del lado del servidor con estos
  literales/CAST específicos en esta instancia (no un malentendido del framing, que está matemáticamente
  verificado) — implementado reusando la misma lógica que sus variantes "small" ya confirmadas
  (`SmallMoney`, `Real`, `SmallDateTime`), documentado como pendiente de re-verificación contra datos
  reales insertados en una tabla (Fase B), en vez de contra literales/CAST del lado servidor.
- `Text`/`Image` quedan sin implementar — requieren manejo especial (`TEXTPTR`/timestamp, lectura
  fragmentada) fuera del alcance de esta fase; leerlos hoy tira `NotSupportedException` explícito.
- Las variantes "N"/nullable de `Float`, `Money` y `DateTime` (`FloatN`, `MoneyN`, `DateTimeN`) no se
  confirmaron con bytes reales — solo `IntN` (vía `SELECT NULL`). Una columna nullable real de esos
  tipos tira `NotSupportedException` hoy; pendiente Fase B con una tabla real.

## Bug real encontrado y corregido: `EedToken.Severity` en la posición equivocada (Fase B)

Al implementar la propagación de errores del servidor como `AseException`, un `SELECT` contra una
tabla inexistente **no tiraba excepción** — `TdsMessage.IsError` daba `false` para un error real.
Causa: `EedToken`'s `severity` se leía como el segundo byte del bloque de 6 después de `msgNumber`
(`state(1)+severity(1)+reservado(4)`), basado en una única muestra de la Fase A3 que era un mensaje
informativo (severity real = 10, coincidencia con 0 al leer mal). Con un error real de servidor
("tabla no encontrada", `severity` real = 16) se confirmó: `severity` es el **último** byte de ese
bloque de 6, no el segundo (`state(1)+reservado(4)+severity(1)`). Con el layout viejo, `severity`
siempre daba 0 sin importar la gravedad real — cualquier error de servidor se clasificaba como
mensaje informativo y nunca disparaba `AseException`. Confirmado con dos muestras independientes
(informativo, severity=10 — justo el límite de "no es error" — y error real, severity=16) que ahora
decodifican correctamente con `IsError => Severity > 10`.

## Bug real encontrado y corregido: deadlock de I/O real con `BEGIN TRANSACTION` (Fase B)

El más serio de los bugs encontrados hasta ahora — no tiraba excepción, **colgaba el socket para
siempre** (el proceso de test quedaba bloqueado, VSTest lo abortaba con "Proceso de host de pruebas
bloqueado" después de varios segundos).

### Síntoma

`AseTransaction.BeginInternal()` (que manda `BEGIN TRANSACTION` por texto) nunca volvía. Aislado por
descarte: el mismo SQL mandado por socket crudo (sin pasar por `Chiola.Tds`/ADO.NET) respondía rápido
y bien — así que no era ASE ni el framing de paquetes. El problema estaba en cómo `TdsConnection.ExecuteAsync`
decidía cuándo dejar de leer.

### Causa raíz

El `TDS_DONE` de `BEGIN TRANSACTION` trae el bit `MoreResults` (status & 0x0001) en **1** — a
diferencia de `SELECT`/`INSERT`/`COMMIT`/`SET ISOLATION LEVEL`, que siempre lo traen en 0 en las
muestras probadas. `ExecuteAsync` usaba ese bit para decidir si seguir el loop (`if (!done.MoreResults)
yield break;`) — con `MoreResults=true`, seguía loopeando y llamaba `HasMoreDataAsync()` de nuevo,
que a su vez llamaba `FillBufferAsync()` para pedir un paquete físico nuevo... que el servidor nunca
manda, porque ya mandó todo lo que tenía para esa respuesta (paquete con EOM ya visto) y está
esperando la PRÓXIMA request del cliente. Resultado: un `read()` de socket bloqueante esperando bytes
que solo llegarían si el cliente mandara algo más — un deadlock real de I/O, no un bug lógico
recuperable con una excepción.

El significado real de `MoreResults=1` acá sigue sin confirmarse (probablemente algún flag interno de
ASE relacionado con "hay una transacción abierta pendiente", no "va a llegar más data en este
intercambio") — lo importante es que **no es una señal confiable de "seguir leyendo del socket"**.

### Fix (dos partes)

1. **`TdsConnection.ExecuteAsync` ya no usa `done.MoreResults` para decidir el loop.** Sigue
   exponiéndolo en el evento `TdsDone` (puede servirle a un consumidor), pero quien manda es
   `HasMoreDataAsync()` — que ya sabe, de forma confiable, si hay más bytes disponibles en el mensaje
   actual sin necesidad de interpretar ningún flag del servidor.
2. **`TdsPacketReader.HasMoreDataAsync()` volvió a su comportamiento "honesto"** (`_pending>0` →
   true; `_eomReached` → false, sin reintentar `FillBufferAsync`) — el fix de la Fase A3
   ("siempre reintentar, ignorar `_eomReached` viejo") en realidad estaba tapando ESTE bug con OTRO:
   forzaba a re-leer un paquete nuevo cada vez que el buffer local quedaba vacío, sin importar si
   correspondía a un mensaje nuevo o si simplemente ya se había terminado de leer el actual. La
   distinción correcta entre "arrancar un mensaje lógico nuevo" (sí hay que ignorar el
   `_eomReached` viejo) y "seguir dentro del mensaje actual" (no hay que reintentar si ya se vio EOM)
   ahora es **explícita**: `TdsPacketReader.BeginNewMessage()` (resetea `_eomReached=false`) se llama
   una vez, a propósito, al arrancar `ExecuteAsync` — justo después de mandar el `TDS_LANGUAGE` — en
   vez de que `HasMoreDataAsync` intente adivinarlo solo.

Este bug es un ejemplo directo de por qué el prompt original pedía evitar los problemas del driver
viejo desde el diseño: acá el fallo no habría tirado ninguna excepción — un consumidor real hubiera
visto la aplicación colgada sin ningún error en el log, exactamente el tipo de bug silencioso que este
proyecto busca prevenir con tests reales contra el servidor real en cada fase.

### Tests

`AseTransactionTests` (Commit, Rollback, Dispose sin commit/rollback, BeginTransaction anidado) — los
cuatro reprodujeron el hang de forma consistente antes del fix y pasan (con tiempos de milisegundos,
no de timeout) después.

## Bug real encontrado y corregido: `TDS_RETURNSTATUS` desincronizaba el stream (Fase B)

Al probar `EXEC @retval = proc` (para leer el `RETURN` de un stored procedure), la query SIGUIENTE
en la misma conexión fallaba con "leer más allá del fin del mensaje". Causa: `TDS_RETURNSTATUS`
(`0x79`) es un token de **tamaño fijo, 4 bytes, sin el patrón reservado(2)+length(2,BE)** que sí
siguen ENVCHANGE/LOGINACK/ROWFMT/CONTROL — no estaba en el `TokenType` enum, así que caía en
`CatchAllToken`, que asumió ese patrón genérico y interpretó los primeros 2 bytes del valor de
retorno como "reservado" y los siguientes 2 como una longitud (`0x0007`=7), tratando de saltar 7
bytes que en realidad eran el `TDS_DONEINPROC` del `EXEC` y el arranque del `SELECT` siguiente —
desincronizando todo lo que venía después. Fix: reconocer `0x79` explícitamente y leerlo como un
`int32` big-endian directo, sin ningún prefijo.

## Bug real encontrado y corregido: `ENVCHANGE` de database no es una fuente de verdad confiable (Fase B)

`AseConnection` necesita saber en qué base de datos quedó la conexión — tanto para reportarla
(`Connection.Database`) como para decidir si hace falta un `USE` cuando el connection string pide una
base distinta a la del login. La Fase A2 asumía que el servidor siempre manda un
`TDS_ENVCHANGE(database)` durante el login informando la base activa (documentado en su momento sin
verificar a fondo). Con un test real contra una base **inexistente** apareció el problema: `Open()`
no tiraba ningún error pese a pedir una base que no existe.

### Causa raíz

TDS 5.0 no tiene ningún campo de "database" en el paquete de login (confirmado en la Fase A2) — así
que pedir una base inexistente no la "solicita" en ningún lado real del protocolo; ASE simplemente
loguea con la default real del usuario y punto. Peor: **`ENVCHANGE(database)` tampoco se manda
cuando no hay una transición real** — ni durante un login a la base default (confirmado: un login
pidiendo `master`, que YA es la default de `sa`, no trae ningún `ENVCHANGE` de database) ni con un
`USE` explícito al mismo nombre en el que ya se está. Nuestro código sembraba la variable `database`
con `options.Database` (lo *pedido*, no lo *confirmado*) antes del loop de login — como para la base
inexistente nunca llegaba ningún `ENVCHANGE` que la corrigiera, `TdsConnection.Database` terminaba
reportando la base pedida-pero-nunca-confirmada, haciendo que la comparación
`tds.Database == options.Database` en `AseConnection.OpenAsync` diera un falso "ya estamos en la base
correcta" y nunca se mandara el `USE` que hubiera revelado el error.

### Fix

1. `TdsConnection.ConnectAsync` siembra `Database` en vacío (no en `options.Database`) y, después del
   login, llama a un `SELECT DB_NAME()` real (`RefreshDatabaseAsync`) — la única forma confiable de
   saber la base activa, sin depender de que el servidor se digne a mandar un `ENVCHANGE`.
2. `AseConnection.OpenAsync` compara contra ese valor ya confirmado; si difiere de lo pedido en el
   connection string, manda `USE <base>` — si la base no existe, esto tira y `Open()` falla
   correctamente (bug #6 del prompt original: el estado queda en `Closed`, nunca colgado). Si el
   `USE` tiene éxito, se vuelve a llamar `RefreshDatabaseAsync` para confirmar la base nueva (mismo
   motivo: no confiar en que el `ENVCHANGE` del `USE` vaya a llegar).

### Tests

`AseConnectionTests.Open_WithValidConnectionString_SetsStateOpen` (confirma `Database="master"` sin
depender de ningún `ENVCHANGE`) y `KnownBugsTests.Open_WithNonexistentDatabase_LeavesStateClosed`
(confirma que pedir una base inexistente ahora sí falla, con el estado en `Closed`).

## Pooling real (Fase C1/C2)

`ConnectionPool` reemplaza a `NoOpConnectionPool` como implementación por defecto (`Pooling=false`
en el connection string sigue usando el no-op). Mismo patrón de "generación" que
`SqlConnection.ClearPool()`: `Clear()` bumpea un contador y descarta las conexiones idle ya mismo;
las que están en uso en ese momento quedan marcadas con la generación vieja y se cierran (no se
repoolean) recién en su próximo `Release()`. Un `Timer` por pool barre conexiones vencidas por
`ConnectionIdleTimeout`/`ConnectionLifetime` (ambos deshabilitados por default — el timer ni se
crea si ninguno de los dos está configurado) sin esperar a que alguien las vuelva a pedir.

**`DiscardAsync` vs `ReleaseAsync`**: una conexión que falla DESPUÉS del login exitoso (ej. el `USE`
de `AseConnection.OpenAsync` contra una base inexistente) nunca se libera vía `ReleaseAsync` — eso la
trataría como sana y la devolvería al pool idle. Se agregó `DiscardAsync` específicamente para este
caso (cierre real, nunca vuelve al pool) — sin esto, un test de caos (`Open_RepeatedNonexistentDatabaseFailures_PoolStaysEmpty`)
lo hubiera detectado enseguida: el pool terminaría con conexiones "envenenadas" en su lista idle,
exactamente el problema #2 original del driver viejo.

**Decisión sobre C2 (prueba de "logout antes de cerrar")**: en vez de construir un mock de servidor
TDS dedicado solo para automatizar esa aserción a nivel de bytes, se optó por verificarlo a nivel de
comportamiento observable — `PooledConnection_IsReusedAcrossCloseAndOpen_WithoutLoggingOut` confirma
que `Close()` sobre una conexión pooleada reusa la MISMA instancia de `TdsConnection` (no hizo logout
ni cerró el socket), y `ClearPool_ForcesGenuinelyNewConnection_OnNextOpen` confirma que una conexión
efectivamente descartada por `ClearPool` obliga a una instancia nueva en el siguiente `Open()`. Esto
prueba el contrato completo (reusar no desconecta; descartar sí) sin necesitar inspeccionar bytes de
wire — la verificación a nivel de wire (`LogoutPacket` bien formado) ya está cubierta desde la Fase
A1 (`PacketFramingTests.Flush_EmptyBody_WritesSinglePacketWithOnlyHeader`).

## Bug real encontrado y corregido: leer parcial/con error dejaba bytes sin consumir en la conexión pooleada (Fase C)

El más importante de los bugs de esta fase — apareció recién al activar el `ConnectionPool` real
(hasta entonces, `NoOpConnectionPool` abría una conexión nueva por cada `Open()`, así que nunca había
oportunidad de reusar una conexión en mal estado). Con el pool real anduvieron, entre otros:
`ExecuteReader_SimpleSelect_ReturnsExpectedRow`, `ExecuteScalar_ReturnsFirstColumnOfFirstRow` — tests
sin ningún error de servidor de por medio — con `InvalidOperationException: Se intentó leer más allá
del fin del mensaje TDS` o `Llegó un TDS_ROW sin un TDS_ROWFMT previo`.

### Causa raíz — dos variantes del mismo problema

1. **Tirar `AseException` apenas se ve un `TdsMessage{IsError:true}`**, tanto en
   `AseDataReader.AdvanceToNextRowSetAsync`/`Read()` como en `AseCommand`'s `DrainForRecordsAffectedAsync`/
   `ExecuteStoredProcedureAndAssignOutputsAsync` y en `AseConnection`/`AseTransaction.DrainAsync`. Un
   error de servidor real (ej. `SELECT` contra una tabla inexistente) SIEMPRE viene seguido de un
   `TDS_DONE` — tirar antes de leerlo deja esos bytes sin consumir. La conexión, ya "sucia", volvía
   igual al pool (`AseConnection.Close()` no tenía forma de saber que algo quedó a medio leer) — la
   PRÓXIMA vez que se reusaba, esos bytes viejos se interpretaban como el inicio de la respuesta
   nueva, desincronizando todo.
2. **Leer solo una parte de un result set y descartar el reader** — `AseCommand.ExecuteScalar()` (y
   cualquier consumidor que llame `Read()` una sola vez, o ninguna) nunca termina de consumir el
   resto de las filas ni el `TDS_DONE` final si el result set tiene más de una fila. Al hacer
   `Dispose()` del `AseDataReader`, el enumerador simplemente se abandona — mismo problema que el
   punto 1, pero sin necesidad de ningún error de servidor de por medio.

### Fix

- **Nunca cortar el drenaje al ver un error**: todos los puntos de arriba ahora ACUMULAN los
  `TdsMessage` de error en una lista y recién tiran `AseException` después de agotar por completo el
  `IAsyncEnumerable`/`await foreach` — garantiza que el `TDS_DONE` (y cualquier cosa después) siempre
  se termina de leer, haya o no error.
- **`AseDataReader.Close()` drena lo que quede sin leer** antes de liberar el enumerador — así,
  leer solo la primera fila y descartar el reader (el patrón de `ExecuteScalar`) ya no dispara el
  bug: el resto de las filas/tokens se consume igual, aunque el caller no los haya pedido.
- **`AseDataReader.CreateAndInitialize`** ahora envuelve la inicialización en un `try/catch`: si
  `InitializeAsync()` tira (algo que el punto anterior en teoría ya no debería producir, pero puede
  pasar por otras razones), se drena y libera el enumerador ANTES de relanzar — si no, el caller
  nunca recibe una instancia de `AseDataReader` sobre la que llamar `Close()`, y el enumerador queda
  abandonado sin drenar igual.
- **Red de seguridad — `AseConnection.IsDoomed`/`MarkDoomed()`**: para cualquier excepción que NO sea
  un `AseException` "limpio" (ej. una excepción de red real, o un bug de protocolo genuino que ni el
  drenaje pueda resolver), la conexión se marca para descarte real (`pool.DiscardAsync`, no
  `ReleaseAsync`) al cerrarla — nunca vuelve al pool como si estuviera sana. Aplicado en
  `AseDataReader.CloseInternalAsync` (si drenar en sí tira) y en `AseCommand.ExecuteNonQuery`.

### Por qué no apareció antes

Este bug existía DESDE la Fase B (el drenaje-antes-de-tirar nunca estuvo bien implementado), pero
`NoOpConnectionPool` abría una conexión TCP/TDS nueva en cada `Open()` — así que un mensaje mal
drenado se perdía junto con el socket al cerrar, sin ningún efecto observable. Recién con
`ConnectionPool` reusando conexiones reales entre `Close()`/`Open()` los bytes sin leer de una query
anterior pasaron a corromper la siguiente — otro caso de un bug de diseño que solo se manifiesta bajo
pooling real, exactamente la clase de problema que este proyecto existe para prevenir desde el
arranque (ver el punto #2 de la lista original de problemas del driver viejo).

### Tests

Todos los tests de `AseCommandTests`/`AseTransactionTests`/`StoredProcedureTests` que ya existían
sirvieron de regresión real (fallaban de forma intermitente/consistente según el orden de ejecución
antes del fix, en verde después, corrido dos veces seguidas sin flakiness).

## Fachada pública final de `Chiola.Tds` (cierre Fase A4)

Superficie pública final: `TdsConnection`, `TdsConnectionOptions`, `TdsLoginException`, `ITdsLogger`,
la jerarquía `TdsProtocolEvent`/`TdsRowSetStarted`/`TdsRow`/`TdsMessage`/`TdsDone`/`TdsColumnInfo`.
Todo lo demás (`TdsSocket`, `CharsetMap`, los tokens, `TdsPacketReader`/`Writer`, `TdsDataType`) es
`internal` — accesible desde `Chiola.Data.AseClient` vía `InternalsVisibleTo`, pero invisible para
cualquier consumidor externo del paquete. Los `object?[]` de `TdsRow` ya vienen convertidos a tipos
CLR por `Chiola.Tds` mismo — la capa ADO.NET (Fase B) nunca necesita conocer `TdsDataType` ni tocar un
buffer de wire.

## Mapeos no nativos conocidos

**GUID/UUID**: ASE no tiene un tipo wire nativo de UUID — no hay ningún type byte para esto en la
matriz de arriba. Una columna `binary(16)` usada para guardar un GUID se lee simplemente como
`byte[]` a nivel de `Chiola.Tds` (vía `Binary`/`VarBinary`), igual que cualquier otro binario. El
mapeo `byte[16] <-> Guid` es una decisión de la capa `Chiola.Data.AseClient` (Fase B), explícita y
opt-in (vía un `AseDbType.Guid` en el parámetro/columna) — nunca automática ni silenciosa, para no
repetir el problema del driver original (que convertía a Binary sin más, perdiendo la semántica).

## Fase D — paridad de superficie pública (`AseDataAdapter`/`AseCommandBuilder`)

Al escribir `AdoNetSurfaceTests` (ciclo completo `Fill`→editar→`Update`→verificar contra una tabla
real) aparecieron varios bugs reales que ningún test previo ejercitaba, porque nada hasta acá había
usado `DbDataAdapter`/`DbCommandBuilder` de verdad (solo `AseCommand`/`AseDataReader` directos). Cada
uno se encontró y confirmó contra el ASE real, en orden:

### `RowFormatToken` nunca leía el nombre de columna

El layout de `TDS_ROWFMT` reconstruido en la Fase A3/A4 se probó solo con expresiones sin alias
(`SELECT 1`, `SELECT 'hello'`) — se documentó explícitamente como "pendiente confirmar contra una
tabla real". Al correr `SELECT id, name FROM tabla`, el layout real resultó ser
`nameLength(1)+name(N)+usertype(4,BE)+status(1)+type(1)+cola específica+localeLen(1)+locale`, **no**
`status(2,BE)+usertype(4,BE)+type(1)+...` como se había asumido. La razón por la que las columnas
anónimas "funcionaban" antes es coincidencia de aritmética: con `nameLength=0` (sin nombre), el
prefijo real (`1+4+1=6` bytes) suma lo mismo que el asumido (`2+4=6` bytes) — incluso con la
agrupación de campos "equivocada", nadie iba a notar la diferencia porque los valores de
`status`/`usertype` nunca se usaban para nada (solo `type`/`maxLength`/`precision`/`scale` importan).
Con nombres reales (`nameLength>0`), el desface corría todo lo que seguía, produciendo primero
`Tipo TDS 0x00 no soportado` o `Se intentó leer más allá del fin del mensaje` según cuántas columnas
tenía el SELECT. Confirmado con un dump crudo de bytes contra `SELECT id, name FROM tabla` y
contrastando contra los tipos/anchos reales declarados en el `CREATE TABLE` (`id`=Int4/0x38,
`name`=VarChar/0x27 maxLength=50/0x32 — coincide exacto). Fix: `RowFormatToken`/`ColumnFormat` ahora
leen el nombre primero y lo exponen (`ColumnFormat.Name` → `TdsColumnInfo.Name`, antes siempre vacío)
— efecto colateral útil: `AseDataReader.GetName()`/`GetSchemaTable()` ahora devuelven el nombre real
de columna en vez de string vacío.

### `AseDataReader.AdvanceToNextRowSetAsync` usaba `TdsDone.MoreResults` para decidir cuándo parar

Mismo bug de fondo que ya se había encontrado (y arreglado) a nivel de `TdsConnection.ExecuteAsync`
en la Fase A3 (ver más arriba, "no usar `MoreResults` para decidir si seguir leyendo") — pero el fix
nunca se replicó en la capa `AseDataReader`, porque hasta esta fase ningún test pasaba por ahí con un
batch multi-sentencia donde la PRIMERA sentencia no devuelve filas (ej. `DECLARE @x int` +
`SELECT @x = 5` + `SELECT @x AS resultado` — los `DECLARE @x int; EXEC proc; SELECT ...` de stored
procedures se leen directo desde `TdsConnection`, sin pasar por `AseDataReader`). Al reemplazar
`sp_pkeys` (ver abajo) por una query de catálogo con ese mismo shape, `AdvanceToNextRowSetAsync`
paraba en el primer `TDS_DONE` (el de `SELECT @x = 5`, una asignación sin filas) porque venía con
`MoreResults=false` aunque el batch claramente tenía más para leer — nunca encontraba el
`TDS_ROWFMT` real de la segunda `SELECT`. Fix: igual que en `TdsConnection`, se dejó de mirar
`MoreResults` para cortar el loop — la única señal confiable de "no queda nada más" es que el
`IAsyncEnumerable` subyacente se agote (`MoveNextAsync()` devuelve `false`).

### `DbDataReader.GetSchemaTable()`/`DbCommandBuilder.QuoteIdentifier`/`UnquoteIdentifier` no tienen implementación de base funcional

Las tres son miembros `abstract`/`virtual` de la BCL cuya implementación por defecto tira
`NotSupportedException("Specified method is not supported.")` si no se overridean — no hay forma de
enterarse salvo ejercitando el camino real de `DbCommandBuilder`. `AseDataReader.GetSchemaTable()`
ahora arma un `DataTable` con las columnas bien-conocidas (`SchemaTableColumn`/
`SchemaTableOptionalColumn`) usando la metadata ya disponible en `TdsColumnInfo`. `ProviderType` se
puebla como un `AseDbType` real (no un `int`) porque `AseCommandBuilder.ApplyParameterInfo` hace
`row[SchemaTableColumn.ProviderType] is AseDbType` — si la columna del `DataTable` fuera `int`, el
patrón nunca matchea y el tipo del parámetro generado nunca se setea explícitamente.

`QuoteIdentifier`/`UnquoteIdentifier` se overridearon en `AseCommandBuilder` — pero luego se descubrió
(instrumentando la llamada, ver más abajo) que **`DbDataAdapter`/`DbCommandBuilder` arman el nombre
de tabla base para el UPDATE/DELETE generado concatenando directamente los valores de
`QuotePrefix`/`QuoteSuffix` alrededor de `BaseTableName`, sin pasar por el método virtual
`QuoteIdentifier`** — confirmado agregando un log dentro del override y viendo que nunca se
disparaba durante `adapter.Update(table)` con un `[#tabla]` de todos modos apareciendo en el SQL
generado. Los overrides siguen ahí (correctos y necesarios para no tirar `NotSupportedException` si
algún consumidor los llama directamente), pero **no alcanzan para controlar el quoting real del
nombre de tabla en el UPDATE/DELETE autogenerado**.

### ASE rechaza entrecomillar una `#tabla` temporaria

Sybase ASE tira `[180] The quoted identifier '[#tabla]' is illegal because its first character is
'#', which is ambiguous` si se manda un identificador entre corchetes que empieza con `#` — el
carácter ya tiene significado especial (tabla temporaria) y ASE no permite combinarlo con
entrecomillado. Dado que el mecanismo interno de quoting de tabla-base de `DbCommandBuilder` no pasa
por `QuoteIdentifier` (ver arriba), la única forma de evitar el problema para *cualquier* tabla
(temporaria o no) es no entrecomillar en absoluto: `AseCommandBuilder` deja `QuotePrefix`/
`QuoteSuffix` vacíos por default (a diferencia de SQL Server con `[ ]`). Costo: identificadores que
necesiten entrecomillado real (palabras reservadas, espacios) no van a funcionar con el
`AseCommandBuilder` por defecto — aceptable para esta fase; documentado como limitación conocida, no
un bug pendiente.

### `DbParameter.SourceVersion` tiene una implementación base "falsa"

El getter/setter por defecto de `DbParameter.SourceVersion` (heredado, sin overridear) ACEPTA el
`set` pero el `get` siempre devuelve `DataRowVersion.Default` — no persiste el valor real seteado
(confirmado con una prueba aislada: `param.SourceVersion = DataRowVersion.Original; // luego
param.SourceVersion sigue devolviendo Default`). Esto rompe el WHERE del UPDATE generado por
`DbCommandBuilder`: necesita leer las columnas de comparación con `DataRowVersion.Original` (el
valor ANTES de la edición en memoria), pero sin overridear `SourceVersion` en `AseParameter`, siempre
se lee con `Default` (que para una fila ya modificada resuelve a `Current`) — el WHERE terminaba
comparando contra el valor YA EDITADO, nunca matcheaba la fila real en la base, y el UPDATE afectaba
0 filas. Fix: `AseParameter.SourceVersion` ahora es una property real con backing field.

### Descubrimiento de primary key sin `sp_pkeys`/`sp_helpindex`

TDS5 no manda info de tabla/clave en el `TDS_ROWFMT` de un `SELECT` normal (a diferencia de SQL
Server con `FOR BROWSE`) — sin eso, `DbCommandBuilder` no tiene forma de saber qué columna(s) usar en
el WHERE del UPDATE/DELETE generado (tira `"Dynamic SQL generation ... does not support against a
SelectCommand that does not return any key column information"` si no se le da ese dato explícito
vía `GetSchemaTable()`/`IsKey`).

**`sp_pkeys`/`sp_helpindex` (los stored procedures "estándar" de catálogo ODBC de Sybase/ASE)
resultaron no estar instalados en el ASE de test** — devuelven 0 columnas/filas incluso contra una
tabla real con primary key genuina (confirmado con un dump: `EXEC sp_pkeys 'tabla_con_pk_real'` →
`FieldCount: 0`). No son un paquete que venga garantizado en cualquier instalación de ASE, así que no
son una dependencia confiable.

Alternativa implementada, consultando el catálogo de sistema directo (sin depender de stored
procedures opcionales):

- `sysindexes.status` tiene el bit **`0x800` (2048) prendido si y solo si ese índice hace cumplir una
  PRIMARY KEY** — confirmado empíricamente contrastando 4 combinaciones reales creadas a propósito:

  | Constraint/índice                          | indid | status | bit 0x800 |
  |---------------------------------------------|-------|--------|-----------|
  | `PRIMARY KEY` (clustered, default)           | 1     | 2066   | sí        |
  | `PRIMARY KEY NONCLUSTERED` (constraint)      | 2     | 2050   | sí        |
  | `UNIQUE` (constraint, nonclustered default)  | 2     | 2      | no        |
  | `CREATE UNIQUE CLUSTERED INDEX` (sin constraint) | 1 | 18     | no        |

  El bit `0x02` ("unique") aparece en los 4 casos por igual — no sirve para distinguir PK de UNIQUE
  simple. `0x10` marca "clustered" (aparece en los dos casos clustered, PK o no) — tampoco sirve solo.
  Solo `0x800` distingue específicamente "esta es la PK", clustered o no.
- `sysindexes.keys1`/`keys2`/`keys3` (empaquetado binario de las columnas clave, esquema heredado de
  versiones viejas de Sybase/SQL Server 6.5) llegan como `varbinary` — decodificar el empaquetado
  exacto no hizo falta: **la función builtin `INDEX_COL(tabla, indid, posición)` devuelve el NOMBRE
  de columna directo para la posición N de un índice**, y devuelve `NULL` de forma segura (no error)
  tanto si no hay más columnas en esa posición como si `indid` es `NULL` (sin PK) — permite una sola
  query con `UNION ALL` de las posiciones 1..16 (máximo de columnas por índice en ASE) filtrando los
  `NULL`, sin necesitar conocer `keycnt` de antemano. Confirmado con PK de una columna y compuesta (2
  columnas) — devuelve las columnas en el orden correcto.
- **Tablas temporarias (`#tabla`)**: `sysindexes` sin calificar apunta a la base de datos ACTUAL de
  la sesión (ej. `master`), no a `tempdb`, donde vive la metadata real de una `#tabla` — hace falta
  calificar explícitamente `tempdb..sysindexes`. `OBJECT_ID()` e `INDEX_COL()` sí resuelven `#tabla`
  automáticamente sin calificar (no hizo falta tocarlos), solo `sysindexes` necesitó el calificador
  condicional.

Query final (batch de una sola ejecución, sin necesitar `keycnt` de antemano):

```sql
DECLARE @indid int
SELECT @indid = indid FROM {sysindexes calificado} WHERE id = OBJECT_ID('{tabla}') AND status & 2048 = 2048
SELECT INDEX_COL('{tabla}', @indid, n.number) AS column_name
FROM (SELECT 1 AS number UNION ALL SELECT 2 ... UNION ALL SELECT 16) n
WHERE INDEX_COL('{tabla}', @indid, n.number) IS NOT NULL
```

Implementado en `AseCommand.ResolvePrimaryKeyColumnsAsync`, invocado solo cuando
`CommandBehavior.KeyInfo` está pedido (el `DbCommandBuilder` lo pide específicamente para su reader
de schema) — la query corre síncrona y se drena por completo ANTES del `SELECT` principal del
comando, así que no pisa el ciclo de request/response de la conexión.

### `BaseTableName` vía heurístico de texto, no metadata de wire

Ya que TDS5 no manda el nombre de tabla en el `ROWFMT` de un `SELECT` normal, `AseCommand` extrae el
nombre de tabla con una regex simple (`FROM <identificador>`, primera coincidencia) sobre el SQL de
la propia `AseCommand` — misma limitación estructural que `DbCommandBuilder` ya tiene documentada
(solo sirve para un `SELECT` de una sola tabla, sin joins). No se persiguió la alternativa "real"
(negociar TDS "modo browse" + `FOR BROWSE`, como hace SQL Server) por ser una feature de protocolo
mucho más grande, fuera de alcance de esta fase.

## BCP MVP scope

**No implementado en esta fase — bloqueador real de protocolo, no de tiempo/prioridad.** Se
investigó empíricamente contra el ASE de test y se llegó a un punto concreto donde seguir requeriría
una captura de paquetes de un `bcp`/`isql -b` real para comparar (no se dispone de eso en este
entorno) — no es prudente seguir adivinando bytes de login sin documentar sin esa referencia.

### Lo que sí se confirmó

- **Sintaxis del comando**: `insert bulk <tabla>` — **sin lista de columnas ni tipos**. Se probaron
  variantes con `(col tipo, ...)`, `(col, ...)`, `(tipo, ...)`, mayúsculas/minúsculas, `insert bulk
  into` — todas fallan con `Incorrect syntax near '<primer token dentro del paréntesis>'`. Solo la
  forma sin paréntesis en absoluto pasa el parser SQL. Esto implica que el formato de columnas
  (tipos, anchos, nullability) tendría que viajar enteramente en una estructura tipo `TDS_ROWFMT`
  armada por el cliente y mandada en un buffer `TDS_BULK` (0x07, ya en `BufferType.cs`, sin usar) —
  nunca se llegó a probar esa parte porque el paso anterior (que el servidor acepte "empezar" el bulk
  insert) nunca se destrabó.
- **La database necesita `select into/bulkcopy` habilitado** (`sp_dboption 'select into/bulkcopy',
  true` + `CHECKPOINT`) — confirmado con una base de test dedicada creada para esto
  (`chiola_bcp_testdb`, borrada al terminar la investigación). El bit correspondiente en
  `sysdatabases.status` es `0x4` (confirmado: `master` sin la opción tiene `status=0`, la base de
  test con la opción habilitada tiene `status=4`).
- **El bloqueador real**: incluso con `select into/bulkcopy` habilitado en la base y con el comando
  sintácticamente válido, el servidor responde con el error **`[162] The front end tool you are
  using does not support the feature of bulk insert from host, please use the proper tools for this
  command`** — un rechazo explícito a nivel de identificación de cliente/protocolo, no un error de
  permisos ni de sintaxis.

### Lo que se descartó como causa (probado, sin efecto)

- **El byte `bulk_copy` del paquete `TDS_LOGIN`** (ver `LoginRequest.cs`) — está documentado en el
  layout del login como el campo "obvio" para esto. Se probó en `1` (habilitado): mismo error exacto.
  Se revirtió a `0` — no tiene ningún efecto observable en este servidor, así que no vale la pena
  mantenerlo activado sin saber qué hace realmente.
- **El bitmap de `TDS_CAPABILITY` (request block)**: se probó poniendo los 10 bytes del bitmap en
  `0xFF` (todas las capacidades posibles activadas) — mismo error exacto, carácter por carácter. Esto
  es la evidencia más fuerte de que el gate NO es un bit de capability: si lo fuera, activar TODOS
  los bits debería haber satisfecho cualquier requisito de un bit específico. O el servidor ignora
  este bitmap para esta decisión, o lo interpreta de una forma que este experimento no cubrió.
- **`sp_configure 'enable bulk inserts'`** (opción de servidor, `dynamic`, no requiere reinicio): se
  confirmó explícitamente que quedó en `Config Value=1, Run Value=1` después de setearla (se
  reconsultó `sp_configure` para confirmar, no se asumió), incluso abriendo una conexión
  **completamente nueva** (con `AseConnection.ClearAllPools()` de por medio para forzar un login TCP
  real, no una reutilización de pool) después del cambio — mismo error exacto. Esta opción
  probablemente gobierna la sentencia `BULK INSERT ... FROM 'archivo'` (carga server-side desde un
  archivo en disco del propio servidor, al estilo SQL Server), **no** el protocolo de bulk-copy
  dirigido por el cliente (`insert bulk` + streaming de filas) que es lo que necesita este driver —
  son dos features distintas de ASE que comparten el nombre "bulk insert" de forma confusa. Se
  revirtió a `0` (su valor original) al terminar la investigación, ya que no aporta nada para este
  camino y es una configuración a nivel de servidor compartida con cualquier otra conexión.

### Hipótesis no confirmada (candidato más probable si se retoma esto)

El campo real que gatea esto es probablemente uno de los ~10 rangos "magic" sin documentar del
paquete `TDS_LOGIN` (`magic1` a `magic10` en `LoginRequest.cs`, todos en cero, copiados de la
documentación de FreeTDS que tampoco los tiene decodificados). Sin una captura de referencia de una
sesión `bcp`/`isql -b` real contra este mismo ASE (con Wireshark + filtro `tds`, o los logs verbosos
de `bcp -v`) para diffear byte a byte contra nuestro propio login, seguir probando combinaciones a
ciegas en esos rangos no tiene un punto de parada razonable — es la clase de trabajo que si se
retoma, debería arrancar consiguiendo esa captura, no adivinando más bytes.

### Qué queda funcionando sin esto

Todo lo demás de Fase D (paridad de superficie ADO.NET: `AseDataAdapter`, `AseCommandBuilder`,
`AseConnectionStringBuilder`, `AseClientFactory`) no depende de BCP en absoluto — un consumidor que
necesite cargar datos masivos puede usar `AseCommand`/transacciones explícitas (INSERT en lote dentro
de una transacción) como alternativa, más lento que un BCP real pero funcional con el driver tal
como está hoy.

## Fase E — cross-platform, logging, empaquetado

### Verificación cross-platform (Linux)

No había Docker disponible en esta máquina (`docker`: comando no encontrado, ni en Git Bash ni en
PowerShell) — se usó **WSL (Ubuntu 24.04)**, ya presente en el equipo, como entorno Linux real en su
lugar. Pasos: `.NET 8 SDK` instalado user-local vía el script oficial `dotnet-install.sh` (sin
privilegios de administrador — `sudo` pedía contraseña interactiva, no disponible en este flujo),
apuntando a `$HOME/.dotnet` dentro de la distro; el proyecto se accedió directo vía el mount
`/mnt/c/...` (mismo checkout que Windows, sin clonar aparte); `SERVER_ASE` ya resolvía correctamente
desde WSL (entrada propia en `/etc/hosts` de la distro, preexistente, apuntando a la IP de LAN de esta
misma máquina) y el puerto
5000 respondía.

**Resultado: los 77 tests (`Chiola.Tds.Tests` + `Chiola.Data.AseClient.Tests`) pasan igual en Linux
que en Windows**, sin ninguna skip ni diferencia — incluidos explícitamente los tests de roundtrip de
caracteres especiales (`KnownBugsTests.ExecuteReader_SpecialCharacters_RoundTripCorrectlyThroughParameterAndReader`,
`ñ`/`á`/`é`/`ü`), que son el caso que más le importaba a este requisito (confirma que
`CodePagesEncodingProvider`/`cp850` funciona igual en Linux que en Windows, sin código específico de
plataforma en ningún lado del driver — tal como se diseñó desde la Fase A2).

### Logging

`ITdsLogger` (Fase A3, solo `Warn`) se amplió a la interfaz completa `Trace/Debug/Warn/Error` con
`NullTdsLogger` como no-op por defecto. Call sites agregados en `TdsConnection`: `Debug` en login
exitoso y logout, `Error`/`Trace` en `TDS_EED` según `IsError`. Adaptador opcional nuevo,
`Chiola.Data.AseClient.Extensions.Logging` (proyecto separado, referencia únicamente a `Chiola.Tds` +
`Microsoft.Extensions.Logging.Abstractions`) — `MicrosoftExtensionsTdsLogger` mapea cada método al
nivel equivalente de `ILogger`. Ni `Chiola.Tds` ni `Chiola.Data.AseClient` dependen de
`Microsoft.Extensions.Logging` — la dependencia queda confinada al proyecto adaptador, opt-in.

### Empaquetado NuGet

`Directory.Build.props` ya tenía `Authors`/`Company`/`Copyright`/`PackageLicenseExpression` (MIT)
desde el scaffolding inicial — solo faltaba `Version` (agregado: `0.1.0`, deliberadamente pre-1.0 —
BCP no soportado y la superficie pública puede tener cambios no compatibles hacia atrás todavía).
`dotnet pack -c Release` genera `.nupkg` válidos para los tres proyectos empaquetables
(`Chiola.Tds`, `Chiola.Data.AseClient`, `Chiola.Data.AseClient.Extensions.Logging`), cada uno con
`lib/net8.0/` y `lib/netstandard2.0/` (confirmado inspeccionando el contenido del `.nupkg` con
`unzip -l`, no solo asumido por la config del `.csproj`). Advertencia de NuGet sobre README faltante
en los tres paquetes — no bloqueante, aceptada para esta fase (no se escribió un README de paquete
dedicado).

## Open questions

_(ninguna todavía)_
