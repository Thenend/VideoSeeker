# Contributing to VideoSeeker

**English** · [Español](#colaborar-con-videoseeker)

Thank you for your interest! Any improvement is welcome: fixes, new features, translations or simply reporting a bug.

## How to contribute

- **Bugs and ideas:** open an [issue](https://github.com/Thenend/VideoSeeker/issues) describing what happens, with which video (container, codec) and the version shown at the bottom of Settings.
- **Changes:** fork the repository, create a branch and open a pull request. Small changes focused on one thing are best.
- **Building:** instructions are in the [README](README.md#build-from-source). You need Windows 10/11 x64 and the .NET 10 SDK; Visual Studio is not needed. `pwsh scripts/selftest.ps1` runs the quick self-test (it checks that every text fits and that there are no binding errors).
- **Style:** follow the code around you. The interface is dark and understated: short texts, with explanations in tooltips. Interface texts never name other programs.
- **Interface texts:** never written directly in the code or the XAML. They live in `src/VideoSeeker.App/Localization`: each one is declared in `Strings.cs` and every language gives it a value in its `Strings.<language>.cs` (Spanish, English, French, German, Italian and Brazilian Portuguese). If one is missing in any language, the project does not build. Use them as `S.Name` in code and `{l:Tr Name}` in XAML.
- **Language of the code:** comments and development notes (`docs/STATUS.md`, `docs/PLAN.md`) are in Spanish. Write new comments in whichever of English or Spanish you prefer.

By sending a pull request you agree that your contribution is published under the same license as the project, the [GPL v3](LICENSE) or later.

## If you fork: a favour about the "Support" button

VideoSeeker is free. At the bottom of Settings there is a **Support** button that leads to a [page](https://thenend.github.io/VideoSeeker/apoyar/) where anyone who wants to can buy the author a coffee.

If you publish your own version, **please leave that button as it is**, pointing to the original author (the link is in `src/VideoSeeker.App/AppLinks.cs`). If you'd like to receive support too, add your own button next to it: we think that's great.

This is only a friendly request, not a condition of the license: the GPL allows you to change it. But if VideoSeeker has served as your starting point, keeping it is a simple way to help it keep improving.

---

## Colaborar con VideoSeeker

¡Gracias por tu interés! Cualquier mejora es bienvenida: correcciones, funciones nuevas, traducciones o simplemente avisar de un fallo.

- **Fallos e ideas:** abre un [issue](https://github.com/Thenend/VideoSeeker/issues) contando qué pasa, con qué vídeo (formato, códec) y la versión que aparece abajo en Ajustes.
- **Cambios:** haz un fork, crea una rama y abre un pull request. Mejor cambios pequeños y centrados en una cosa.
- **Compilar:** instrucciones en el [README](README.es.md#compilar). Hace falta Windows 10/11 x64 y el .NET SDK 10.
- **Textos de la interfaz:** nunca en el código ni en el XAML, sino en `src/VideoSeeker.App/Localization` (`Strings.cs` y un `Strings.<idioma>.cs` por idioma; si falta en alguno, no compila). En el código, `S.Nombre`; en XAML, `{l:Tr Nombre}`. No nombran nunca otros programas.

Al enviar un pull request aceptas que tu aportación se publique con la misma licencia que el proyecto, la [GPL v3](LICENSE) o posterior.

**Si haces un fork:** te pedimos por favor que dejes el botón **Apoyar** de Ajustes como está, apuntando al autor original (`src/VideoSeeker.App/AppLinks.cs`). Si quieres recibir apoyo tú también, añade tu propio botón al lado. Es solo una petición amable, no una condición de la licencia, pero ayuda a que el proyecto siga adelante. ¡Gracias!
