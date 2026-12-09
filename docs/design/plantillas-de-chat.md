# Plantillas de chat

La plantilla Jinja de un GGUF (`tokenizer.chat_template`) define cómo el backend arma
el prompt. Una plantilla puede penalizar al arnés: si escribe un dato variable, como el
esfuerzo de razonamiento, en los primeros tokens, cambiarlo entre turnos invalida el
prefijo en caché y el backend vuelve a procesar toda la conversación. Corregir la
plantilla en el preset lo corrige para todos los clientes.

Una plantilla gestionada es un tercer tipo de recurso, junto a modelos y companions. Se
reutiliza entre modelos y presets, por eso tiene registro, comandos y ámbitos propios.
Sigue las reglas de [modelos y companions](modelos-y-companions.md): registro con
nombre, origen remoto con revisión fijada, update/upgrade explícitos, verificación y
retiro. No hereda los estados propios de un GGUF, como shards o cuantización: es un
archivo de texto plano.

## Origen

| Origen | Declaración | Revisión |
|---|---|---|
| Hugging Face | `usuario/repositorio` | Commit fijado al resolver |
| URL HTTP(S) | `url` | Ninguna: sólo existe el contenido actual de la URL |
| Archivo local | `file` sin `repository` ni `url` en recetas, o ruta en `template add` | No aplica |

**Hugging Face.** Sin `file`, usa `chat_template.jinja` en la raíz del repositorio; si
no existe, la plantilla no se encuentra y el usuario indica el archivo. La forma corta
admite parámetros de query, en cualquier orden: `file` (ruta dentro del repositorio) y
`rev` (commit, rama o tag). Ejemplo:
`peculiar-ragdoll/Qwen-Sharp-Chat-Templates?file=chat_template_oneline.txt&rev=main`.
Como en los modelos, la resolución usa la API de Hugging Face y registra por separado
la referencia seguida y el commit al que resolvió. Un commit explícito queda fijo; una
rama o un tag explícitos se siguen aunque cambie su destino. Sin `rev`, la primera
resolución prueba `main` y después `master`; si no existe ninguna, se informa el error y
se pide `rev`. La rama elegida pasa a ser la referencia seguida.
El YAML conserva la forma declarada, como intención. La normalización vive en el
registro y la resolución de `.coquena/` (del proyecto o global): repositorio, archivo,
referencia seguida y commit resueltos. Dos declaraciones escritas de distinta forma
que resuelven el mismo archivo comparten registro. Comparten la copia física sólo si
siguen la misma referencia: compartir bytes no cambia el seguimiento de cada
declaración.

**URL HTTP(S).** Se admite cualquier host. Al descargar se registra el SHA-256 del
contenido; `update` descarga de nuevo y compara el hash para informar una actualización
disponible, y `upgrade` adopta ese contenido. Mientras tanto se sigue usando la copia
local. No se puede fijar una revisión anterior ni recuperarla. `url` no admite `rev` ni
`file`.

**Archivo local.** Relativo a la base de la receta. Es un recurso aportado: Coquena no
lo copia, no lo actualiza ni lo borra.

## Declaración en la receta

La clave raíz `templates` agrupa las plantillas. Sus claves son aliases con las mismas
reglas que en `models` y `companions`: dos claves con la misma selección comparten
registro e instalación física, lo que permite reutilizar una plantilla entre presets.

```yaml
templates:
  qwen4-sharp:
    repository: peculiar-ragdoll/Qwen-Sharp-Chat-Templates
    file: chat_template_oneline.txt
    rev: main
  propia:
    file: ./templates/mia.jinja
  desde-url:
    url: https://example.com/plantillas/chatml.jinja
presets:
  qwen4-q4:
    args:
      chat-template-file: template://qwen4-sharp
```

- Campos: `repository`, `url`, `rev` y `file`. El bloque usa `rev`, no `revision`.
- Se declara un único origen: `repository`, `url` o `file` solo. `url` no se combina
  con los otros dos.
- Con `repository`, `file` es la ruta dentro del repositorio, opcional (por defecto
  `chat_template.jinja`), y `rev` omitida sigue la regla de Hugging Face descripta arriba.
- Con `url`, `rev` y `file` no se admiten.
- Sin `repository` ni `url`, `file` es una ruta local; `rev` no se admite.
  La identidad es `proyecto/clave`, como la de un modelo local.
- Cada plantilla selecciona un único archivo. Un repositorio con varias plantillas, o
  sin el archivo convencional, se declara con un alias por archivo, sin inferencias.
- La forma corta (escalar) equivale al bloque largo: `usuario/repositorio[?file=…&rev=…]`
  equivale a `repository`, y una URL a `url`.

## Referencia en presets

`template://<nombre>` identifica un alias declarado en `templates` en la receta efectiva.
El vínculo se resuelve a una ruta absoluta antes de emitir el INI o la CLI, como
`companion://`. Lo usan parámetros de texto de ámbito modelo, como
`chat-template-file`; `preset bind` la escribe. Una referencia inexistente es error
incluso en modo permisivo.

`chat-template-file` admite también el origen sin declararlo en `templates`, por ejemplo
`chat-template-file: peculiar-ragdoll/Qwen-Sharp-Chat-Templates`:

- Un valor que empieza con `./`, `../`, `/`, `.\`, `..\` o `\`, con una letra de unidad
  (`D:`) o con una ruta UNC es siempre una ruta local; si no existe, es error.
- Cualquier otro valor es local si existe como archivo relativo a la base de la receta;
  si no, se resuelve como origen remoto.

Una referencia que no se resuelve (archivo local inexistente, origen remoto inválido o
no encontrado, alias inexistente) deja el preset mal formado: la validación lo rechaza
y no se puede cargar el preset ni hacer `up` de la receta.

Es una regla propia de las plantillas: los selectores de modelos y companions se
reconocen por su forma (`:cuantización`), no por la existencia de un archivo.

El adaptador de llama.cpp declara la regla `conflicts` del
[vocabulario declarativo](catalogo-de-parametros.md#composición-y-vocabulario-declarativo)
entre `chat-template` y `chat-template-file`. Se rechaza cuando ambos argumentos
llegan al mismo modelo, incluso en modo permisivo. Al publicar se considera la
configuración efectiva del servicio de destino, que puede ser compartido.

## Registro e identidad

El registro identifica una plantilla remota por su selección resuelta (repositorio,
archivo y revisión, o URL), sin cuantización ni `#tipo`; el YAML no se reescribe con
esa forma. Un archivo local registrado con
`template add <ruta> --name <nombre>` es externo y su clave coincide con la de la
receta. El nombre local sigue las restricciones de los nombres locales de modelos.

`template add` puede reemplazar el archivo externo asociado a un nombre existente.
El usuario confirma el reemplazo de forma interactiva o con `--yes`. El registro
conserva el nombre y las configuraciones activas mantienen sus archivos. Al
preparar el ámbito de proyecto, manda el origen declarado por el YAML. En el
ámbito global manda el registro y las definiciones YAML llegan por importación.

`preset apply <preset>` publica la configuración actualizada de un preset y
`up` publica el conjunto de la receta. `preset withdraw <preset>` retira una
publicación individual. `load <preset>` carga en memoria la configuración que
ya está publicada.

Si la plantilla cambia de ruta, la publicación conserva la ruta anterior
hasta que se aplique de nuevo el preset. Si se edita el contenido del mismo
archivo, el backend lee esos bytes cuando vuelve a cargar el modelo.
[El reinicio del servicio conserva la composición publicada](persistencia-proyectos.md#ini-y-estado-remoto).

El registro conserva el repositorio, la referencia seguida, el commit descargado, la ruta
y el SHA-256 completo del archivo. La disponibilidad exige que el archivo exista y sea
texto UTF-8 legible, sin límite de tamaño. Coquena no valida la sintaxis Jinja ni exige
una extensión: `.jinja` es la convención y cualquier archivo de texto sirve. Si el
backend la rechaza al cargar, esa decisión es del backend.

## Ámbitos e importación

- **Receta:** referencia remota o archivo local.
- **Global:** referencia remota, o archivo local registrado como externo con
  `template add <ruta> --name`.

Una plantilla local de receta llega al ámbito global por la
[importación](servicios-recetas.md#importación-global) con la misma regla que los modelos
con archivos locales: se promociona la identidad (`proyecto/clave` pasa a `clave`), no
se copia el archivo y la ruta relativa se resuelve contra la base original conservada
localmente.

## Seguimiento y actualización

Se aplican las reglas de [seguimiento y actualización](modelos-y-companions.md#seguimiento-y-actualización-de-gestionados).
`update` consulta la referencia que sigue cada declaración:

- La misma ruta con contenido distinto es una actualización disponible.
- Si la referencia avanza a otro commit con la misma ruta y los mismos bytes, el plan
  registra el commit observado y no hay propuesta: se conserva la instalación actual.
  La próxima consulta vuelve a resolver la misma rama o tag.
- Si desaparece la ruta seguida, se busca el traslado por contenido, con la identidad
  que informa Hugging Face para cada archivo. Un único archivo con los mismos bytes es
  una propuesta que `upgrade` puede adoptar. Si no hay ninguno o hay varios, se informa
  y se pide indicar `file` en el YAML.
- Si desaparece la rama o el tag seguido, se informa y se pide la nueva referencia en
  el YAML. La aparición de la otra rama predeterminada no cambia el seguimiento.

Mientras no se adopte una propuesta se conserva la instalación anterior. `upgrade`
aplica el plan junto con el resto de los recursos del conjunto: prepara todas las
plantillas y modelos antes de publicar inventario y resoluciones, y un fallo conserva
la resolución anterior completa. Actualiza el estado derivado del ámbito, conserva los
vínculos de los presets y no modifica el YAML. Para una URL, la comparación es por hash
del contenido, como se describe en Origen.

Al recuperar desde una resolución de Hugging Face, se utiliza el commit y la ruta
resueltos. Si un traslado se adoptó con `upgrade`, se recupera el archivo de
destino guardado aunque el YAML conserve la ruta original.

## Verificación

`verify` incluye las plantillas con el mismo criterio que modelos y companions. La
auditoría rápida comprueba que el archivo exista y sea texto UTF-8 legible. Con
`--checksum` compara además los bytes con el SHA-256 de referencia registrado; un
archivo local del usuario sin hash de referencia se informa como tal y la auditoría
exhaustiva devuelve el mismo resultado que para un modelo externo sin referencia.
La consulta de cambios del origen corresponde a `update`; la sintaxis Jinja y su
ejecución, al backend.

## Retiro

`template remove` borra únicamente los archivos propios de una plantilla gestionada y
conserva los externos. Rechaza el retiro si la usa un preset registrado, una
combinación preparada o una configuración protegida de un servicio. Comprueba el
estado guardado y las recetas registradas legibles del ámbito. Si una receta no
puede comprobarse y el estado registrado no muestra uso, informa qué definición
quedó sin comprobar y permite continuar. Como en los modelos,
el retiro queda registrado como pendiente antes de borrar archivos: una preparación o
publicación concurrente se confirma antes, y entonces el retiro se rechaza, o encuentra
el retiro pendiente y no usa la plantilla. Si un borrado falla, repetir el comando
completa el retiro.

## Limpieza

Las revisiones anteriores de una plantilla gestionada entran en la
[limpieza](actualizacion-y-limpieza.md#limpieza) con las mismas protecciones
automáticas que los modelos: locks, última buena e instancias activas. No hay
`protect` ni `unprotect` manuales.

## Servible

El preset requiere, además de su modelo y companions, que la plantilla referenciada
esté disponible. La compatibilidad con el backend la decide éste al cargar, como en los
companions: Coquena no la certifica ni registra con qué build se validó.

## Extraer la plantilla embebida

`template extract <modelo|ruta GGUF> <archivo.jinja>` copia `tokenizer.chat_template` a
un archivo para editarlo.

- Una ruta a un GGUF se lee directamente.
- Un modelo del ámbito disponible se lee de su archivo local, sin red.
- En otro caso, el selector se resuelve con el mismo criterio de selección que una
  descarga, incluidas sus reglas de interacción ante varias variantes, y se lee sólo la
  cabecera remota necesaria, con la inspección acotada de la selección de modelos. No
  descarga pesos.

Si el archivo de destino existe, se pide confirmación para reemplazarlo
(«¿Reemplazar `ejemplo.jinja`?»); `--yes` la da por anticipado y, sin interacción
disponible ni `--yes`, se rechaza sin escribir.

El archivo generado queda fuera de la gestión de Coquena: no guarda vínculo con su
origen. Para gestionarlo se registra después con `template add`.

## Límites

- No se valida el contenido Jinja ni la compatibilidad con el backend.
- La inspección de la cabecera de un GGUF remoto usa el presupuesto de inspección
  de modelos.
- No se infiere una plantilla de un modelo ni de un repositorio.
- La plantilla embebida en el GGUF no es un origen de registro.
