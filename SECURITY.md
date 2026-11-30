# Política de seguridad

## Versiones con soporte

Se corrigen los problemas de seguridad en la **última versión publicada** (la que figura como *Latest* en
[Releases](https://github.com/Ayrton09/AO-2027/releases)). Las versiones anteriores no reciben arreglos: actualizá el
servidor y la app de escritorio a la última.

| Versión | Soporte |
| --- | --- |
| La última publicada | Sí |
| Las anteriores | No |

## Cómo reportar una vulnerabilidad

**No abras un issue público.** Usá el reporte privado de GitHub:

1. Entrá a la pestaña **Security** del repositorio.
2. Tocá **Report a vulnerability**.
3. Contá qué encontraste, en qué versión, y cómo reproducirlo paso a paso.

Así el reporte sólo lo ve el mantenedor hasta que haya un arreglo publicado.

Ayuda mucho que el reporte traiga:

- la versión del servidor y de la app (o el commit);
- si hace falta una cuenta, un personaje o un rango de staff para reproducirlo;
- qué puede hacer alguien con eso (entrar a una cuenta ajena, duplicar objetos, tirar el servidor, leer archivos, etc.);
- un ejemplo mínimo, si lo tenés.

## Qué cubre

- El servidor (`server/`): el protocolo, el login y las cuentas, el panel de administración, el guardado en la base, el
  anticheat y cualquier forma de hacer desde un cliente algo que el juego no permite.
- El cliente web (`client-web/`) y la app de escritorio (`desktop/`), incluida la actualización automática.
- Los scripts y paquetes para hostear (`hosting/`), incluida la actualización firmada del servidor.

## Qué no cubre

- Servidores de terceros que cambiaron el código o la configuración.
- Ataques que necesitan acceso a la PC donde corre el servidor.
- Problemas de las dependencias que ya tengan un aviso público y se arreglen actualizándolas (avisá igual si afectan al
  juego de una forma particular).
- La caída de un servidor por pura cantidad de tráfico desde muchas máquinas.

## Qué esperar

El proyecto lo mantiene una sola persona. El reporte se contesta en cuanto se pueda, y lo confirmado se arregla en una
versión nueva. Cuando el arreglo esté publicado, el reporte puede hacerse público con crédito para quien lo encontró, si
lo quiere.
