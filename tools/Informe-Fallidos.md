# Informe de estudios fallidos

`Informe-Fallidos.sql` contiene tres consultas que sacan los estudios que han fallado en la migración (`Failed`) o en la verificación (`VerifyFailed`), sus instancias y el motivo. Cada consulta es una hoja del Excel. **Solo leen** y no crean nada en la base.

El resultado contiene datos de pacientes: trátalo como tal.

## Uso

1. Espera a que la migración y la verificación hayan terminado, y **exporta antes de reintentar o reiniciar estudios**: al hacerlo se pierde el motivo anterior.
2. Busca los ids de las migraciones:

   ```sql
   SELECT "Id", "Name", "Status", "VerificationStatus" FROM "Migrations" ORDER BY "Id";
   ```

3. Abre `Informe-Fallidos.sql` en DBeaver o pgAdmin, cambia `ARRAY[61, 62]` por tus ids **en cada consulta** (con una sola migración, `ARRAY[61]`) y ejecútalas de una en una.
4. Exporta cada resultado: en DBeaver, *Exportar datos* → *XLSX*; en pgAdmin, descarga en CSV.

Si se importa un CSV en Excel, pon como **texto** las columnas PatientID y Accession, para no perder los ceros de la izquierda. Excel admite 1.048.576 filas por hoja: si la hoja de instancias pasa de ahí, déjala en CSV o saca una migración cada vez.

| Hoja | Contenido |
|---|---|
| 1 · Resumen | Estudios e instancias por migración, fase y motivo |
| 2 · Estudios | Una fila por estudio: identificación, recuentos, intentos, fechas y motivo completo |
| 3 · Instancias | Una fila por instancia de esos estudios, con su situación y el motivo del estudio |

## Columna «Situación» de las instancias

| Valor | Significado |
|---|---|
| Falta en destino | La verificación de nivel 2 no la encontró |
| Falta en destino (estudio entero) | El estudio no está en el destino |
| Está en destino | La verificación de nivel 2 la encontró; el estudio falló por otras instancias |
| Rechazada por el destino | El origen indicó que el destino la rechazó |
| Rechazada por el destino (estudio entero) | El destino rechazó todas las instancias del estudio |
| Sin determinar (lista de faltantes recortada) | Faltan más de 500 y no se sabe si esta es una de ellas |
| Sin determinar | No hay datos por instancia: nivel 1, o un fallo de migración sin detalle |
| Sin UIDs de origen guardados | El estudio no tiene instancias guardadas: sale en una sola fila |

## Límites

- El motivo es **del estudio** y el de su **último intento**. Para los anteriores, ver la consulta 2.3 de [Consultas-SQL.md](Consultas-SQL.md).
- Faltantes: la aplicación guarda como máximo **500 UIDs por estudio**; el recuento sí es completo.
- Rechazadas: como máximo **50 UIDs por estudio**, y solo si el PACS de origen los envía.
- De las instancias que sobran en el destino solo se conoce el número.
- Los estudios cancelados o que aún esperan un reintento no se incluyen.
