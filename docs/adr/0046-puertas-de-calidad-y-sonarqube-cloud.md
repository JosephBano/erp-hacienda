# ADR-0046 — Puertas de calidad en CI y SonarQube Cloud

- **Estado:** Aceptado (2026-12-21, decisión del propietario)
- **Fecha:** 2026-12-18
- **Fase del roadmap:** transversal (Art. 12)
- **Relacionado:** ADR-0030 (accesos), ADR-0032 (formato y lint), ADR-0039 (protección de ramas)

## Contexto

La CI ya obliga a compilar, formatear y pasar las pruebas, y `main` y `develop` exigen esos checks
también al propietario. Aun así quedaban huecos, comprobados el 2026-12-18 sobre `09d17eb`:

- Nada medía la cobertura, y 7 de los 13 proyectos de pruebas del backend no podían medirla.
- El lint admite avisos sin límite: 31 en `field-app` y 30 en `admin-web`.
- `npm ci || npm install` instalaba otras versiones sin avisar si el lockfile no cuadraba.
- Nada revisaba las dependencias, y ya hay vulnerabilidades conocidas en NuGet y npm.
- CodeQL informa y no bloquea. Su promoción estaba prevista para el 2026-11-15.

## Decisión

**La calidad funciona como un trinquete: se fija el nivel actual como mínimo y solo puede subir.**

1. **Cobertura mínima** del backend, total y por módulo (`scripts/check-coverage.py`; hoy 89,1 % de
   líneas, mínimo 88 %), y de `field-app` (Jest; hoy 87,3 %, mínimo 86 %), dentro de
   los checks que ya son obligatorios. Se añade `coverlet.collector`, ya usado en la solución, a los
   proyectos de pruebas que no lo tenían.
2. **Avisos de lint con tope** en el número actual.
3. **`npm ci` sin alternativa.**
4. **Revisión de dependencias** en cada PR: rechaza las nuevas con vulnerabilidad alta o crítica.
5. **SonarQube Cloud** como análisis adicional, en un PR propio después de este.
6. **Checks obligatorios nuevos**, cuando hayan corrido en verde al menos una vez: `dependency-review`,
   `Analyze (csharp)`, `Analyze (javascript-typescript)` y, más tarde, el de SonarQube. Se cambian a la
   vez en GitHub y en `.github/branch-protection.expected.json`.

### SonarQube Cloud: qué hace falta

1. Importar el repositorio en SonarQube Cloud y desactivar el análisis automático, que no recibe la
   cobertura.
2. Crear el secreto `SONAR_TOKEN` en el repositorio. Lo hace el propietario.
3. Añadir un job con `dotnet-sonarscanner`, que envuelve la compilación de .NET, y los informes de
   cobertura en formato OpenCover (backend) y LCOV (clientes).
4. Dejar el quality gate sobre **código nuevo**. Exigirlo sobre todo el código bloquearía cualquier PR
   por deuda antigua.

## Alternativas consideradas

**SonarQube autoalojado.** Exige mantener un servidor, y los runners de GitHub tendrían que llegar a
él por la red privada. La edición gratuita tampoco analiza PR, que es donde se necesita el bloqueo.

**Solo CodeQL y cobertura.** Cubre seguridad y pruebas, pero no duplicación, complejidad ni cobertura
del código nuevo.

**Exigir de entrada un número alto de cobertura.** Invita a escribir pruebas triviales para llegar.

## Consecuencias

**Lo bueno.** Un PR que baja la cobertura o añade avisos no entra. Uno que trae una dependencia
vulnerable queda en rojo, y tampoco entrará cuando ese check sea obligatorio (punto 6).

**Lo malo.** La cobertura dice qué líneas se ejecutan, no si la prueba comprueba algo. `admin-web`
queda sin mínimo: medirlo exige una dependencia nueva (`@vitest/coverage-v8`), que se propone aquí y
se añade con el PR de SonarQube.

**Lo que hay que vigilar.** Que nadie baje un mínimo para pasar un PR. Subirlos es parte de cerrar
cada fase.

**Condición de reversa.** Retirar SonarQube Cloud si deja de ser gratuito para repositorios públicos
o si sus avisos no cambian ninguna decisión en tres meses.
