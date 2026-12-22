# ADR-0045 — El autor de un registro sale de la sesión, nunca del cliente

- **Estado:** Aceptado (2026-12-21, decisión del propietario)
- **Fecha:** 2026-12-18
- **Fase del roadmap:** transversal (Art. 4)
- **Relacionado:** issue #31, ADR-0008 (sincronización), ADR-0026 (recepciones)

## Contexto

Los eventos de animal y de lote, las correcciones, los ordeños y los consumos guardaban el autor
que enviaba el cliente, por REST y por sincronización. Cualquier usuario con permiso de escritura
podía firmar un registro inmutable con el nombre de otra persona. Las recepciones de inventario ya
tomaban el ID de la sesión, pero aceptaban el nombre escrito. La clasificación por peso firmaba con
un texto fijo, sin persona.

## Decisión

**Todo registro se firma con el ID y el nombre del usuario autenticado.** Lo resuelve
`RecordAuthor.From(ICurrentUser)`, en el kernel compartido, y lo usan los siete caminos anteriores y
el pesaje al nacer, que hasta ahora se firmaba como «sistema».

- `recordedBy`, `recordedById` y `recordedByLabel` se siguen aceptando en las peticiones y se
  ignoran. La sincronización rechaza campos desconocidos, así que quitarlos rompería los teléfonos
  con una versión anterior.
- `appliedByUserId` no cambia. Quien aplica un tratamiento puede no ser quien lo registra.
- El panel web deja de pedir «Registrado por».

## Alternativas consideradas

**Rechazar la petición si el autor no coincide.** Bloquearía los teléfonos ya instalados, que envían
el texto fijo `field-app`.

**Quitar los campos del contrato.** Es lo más limpio y queda para cuando ningún cliente los envíe.

## Consecuencias

**Lo bueno.** El historial dice quién usó la sesión, y no depende de lo que escriba nadie.

**Lo malo.** Los registros anteriores conservan el autor que se escribió entonces (Art. 1): su
autoría no está verificada.

**Lo que hay que vigilar.** El autor es quien **sincroniza**. Si dos personas comparten un teléfono
y la segunda inicia sesión con registros de la primera aún sin enviar, esos registros quedan a
nombre de la segunda. Cerrar la sesión no vacía la cola. Se anota en `docs/BACKLOG.md`.

**Condición de reversa.** Que haga falta registrar en nombre de otro. En ese caso se añade un campo
propio para la otra persona, sin tocar el autor.
