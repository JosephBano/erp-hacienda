# ADR-0044 — El cierre técnico de una fase se separa de su validación en finca

- **Estado:** Aceptado (2026-12-21, decisión del propietario)
- **Fecha:** 2026-12-18
- **Fase del roadmap:** transversal
- **Modifica:** Art. 11 de la Constitución. Reemplaza la condición de reversa del ADR-0043
  (reabrir solo con una finca). El resto del ADR-0043 sigue vigente.

## Contexto

El proyecto nació con un cliente y una finca disponibles, y el Art. 11 ató el cierre de cada
fase a que alguien la usara allí. Hechos posteriores:

- El cliente del piloto se desvinculó en septiembre de 2026 (ADR-0040) y el segundo prospecto
  desistió en octubre (ADR-0043).
- Las fases 3 y 3.5 no pueden cerrarse, y el ADR-0043 impide reabrir el producto sin una finca.
  El avance depende de algo que el proyecto no controla.
- La regla tampoco garantizó calidad. La Fase 3 se cerró en falso el 2026-08-02. El 2026-12-18
  siguen en el código defectos de fases dadas por terminadas: el autor de un evento lo decide el
  cliente (#31) y un permiso nunca llega a la base de datos (#91).

La regla mezcla dos preguntas distintas: si el software funciona, y si le sirve a alguien. La
primera la puede responder el proyecto. La segunda necesita una finca.

## Decisión

**Separar el cierre técnico, que permite avanzar, de la validación en finca, que se registra
cuando ocurre.**

1. **Cierre técnico.** Una fase se cierra cuando se cumplen las cuatro condiciones:
   1. Su recorrido completo se ejecuta de punta a punta sobre la finca de demostración, con datos
      ficticios, en la web y, si la fase lo incluye, en un teléfono físico.
   2. Cada paso del recorrido que se pueda automatizar tiene su prueba en CI.
   3. No quedan defectos abiertos que pierdan, dupliquen o falseen datos, ni que permitan actuar
      sin permiso.
   4. La evidencia queda fechada en el `test-e2e.md` de la fase, con el commit probado.
2. **Validación en finca.** Es un hito aparte con los criterios de salida originales del ROADMAP.
   Nunca se da por hecho ni se infiere del cierre técnico, y no bloquea la fase siguiente.
3. **Las fases ya construidas se vuelven a comprobar.** Ninguna hereda el cierre técnico. Se añade
   la **Fase S — Saneamiento**, que repasa las fases 1 a 3.5 antes de construir algo nuevo.
4. **El proyecto se reabre sin esperar a una finca.** Staging y monitorización siguen apagados,
   como decidió el ADR-0043. La finca de demostración corre en local.
5. **Servir a una finca real sigue exigiendo el Art. 2 completo:** copia externa, restauración
   probada y monitorización.

## Alternativas consideradas

**Mantener el Art. 11 y esperar un cliente.** Es lo que detuvo el proyecto. Sin una demostración
que funcione, también es más difícil conseguir ese cliente.

**Eliminar el criterio de uso y cerrar por avance del código.** Es la causa del cierre en falso de
la Fase 3. Quita el bloqueo y también la exigencia.

**Buscar una finca que solo pruebe.** No se descarta, pero vuelve a poner el avance en manos de un
tercero.

## Consecuencias

**Lo bueno.** El avance depende del proyecto. «Cerrada» pasa a significar algo comprobable, y la
demostración sirve para probar, para el portafolio y para mostrar a un posible cliente.

**Lo malo.** Los datos ficticios no descubren lo que descubre un empleado con guantes y sin señal.
Una fase con cierre técnico puede necesitar cambios cuando llegue una finca.

**Lo que hay que vigilar.** Que nadie presente un cierre técnico como uso real, y que la finca de
demostración no se arme a medida para que todo pase.

**Condición de reversa.** Revisar esta decisión cuando haya una finca activa, para decidir si sus
criterios vuelven a condicionar el orden del trabajo.
