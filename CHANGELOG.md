# Changelog — EiyudenKBM

## [1.2.0 — Click Everything in All Menus, Tabs, Popups & Maps] — 2026-12-18
- **Universal Clickable Bottom Key-Help Bar (`KeyHelpMenu`)**: clicking any prompt on the bottom bar (`[G] Sort`, `[T] Switch View`, `[R] Auto-Equip`, `[T] Toggle Map Icons`, `[SPC] Confirm`, `[ESC] Back`, etc.) triggers its exact `InputActionMode` across every screen in the game.
- **Universal Clickable Tabs (`UIListTabs`, `RestaurantTab`)**: click any category tab directly in Inventory, Help, Tactics/Auto-AI, Warehouse (Sell/Store/TakeOut), Shops, Restaurant, and more.
- **Full Clickable Top Carousels (`MainMenu`, `MapWindow`)**: click the full left/right header pills (`[World]` / `[Map]` / `[Story]` and all Main Menu sections) OR click any outer carousel section icon to jump smoothly to it.
- **Full Interactive Maps & World Map (`UIMap`, `UIWorldMap`, `WorldMapScrollList`)**:
  - **Mouse Wheel Zoom** when hovering the Area Map or World Map viewport.
  - **Clickable Zoom `+` / `-` & Slider**, **clickable pan arrows**, and **clickable dungeon/castle floor-switch arrows** (`CheckMapSwiching`).
  - **Direct World Map Pin Clicking**: hover and click any region/town icon directly on the World Map (automatically jumping pages if needed) plus clickable page arrows.
  - Smart Left-Click map drag (only pans inside the map viewport when not clicking UI buttons/sliders/arrows).
- **Direct Mouse Hover & Click Across ALL Remaining Menu Screens (`FullMenuMousePatches`)**:
  - **Popups & Quantity Selectors**: `PopupSelector` (Use/Discard), `SimplePopupSelector`, `NumberSelector` (click `-`/`+`/center confirm + mouse wheel), and `SelectListWindow`.
  - **Party Formation (`PartyFormationWindow`)**: hover & click any hero slot (Front/Rear/Support/Accompany) to swap in 2 clicks.
  - **Equipment (`EquipmentWindow`) & Rune Shop (`UIRuneShopEquipment`)**: hover & click hero cards and every Equipment/Rune slot directly.
  - **Inventory Target & Magic (`InventoryItemScrollList`, `UseMagic`)**: hover & click caster portraits/arrows and party member cards when healing/buffing.
  - **Character Status (`CharaStatusWindow`)**: hover & click rune slots directly.
  - **Tactics / Auto-AI (`MenuAutoAi`)**: click hero portraits, major policy rows, and priority edit strips.
  - **Blacksmith (`BlackSmithWindow`)** & **HQ/Inn Party Organization (`PartyOrganization`)**: click hero strips/arrows, active 6-slot formation icons, and candidate roster icons.

## [1.1.0 — Precision UI Hitboxes, Battle Target Clicking & Stability Polish] — 2026-12-18
- **New `HitboxUtility` visual hitbox engine**: computes exact screen-space hitboxes combining root `RectTransform` with bounded child `Image`/`TMP_Text` visuals (ignoring `UIParticle` glows and fullscreen backdrops), validates ancestor `CanvasGroup` visibility (`alpha > 0.05`), clips to `ScrollRect` viewports and ancestor `RectMask2D`/`Mask` bounds, and resolves overlapping buttons using normalized center-distance + smallest-area best-fit scoring (with a proximity fast-path for zero-stutter long lists).
- **Optional Visual Hitbox Debug Overlay**: toggleable via `Ctrl+F9`, `F8` settings panel, or `DebugShowHitboxes` in `EiyudenKBM.cfg` (default `false`) to inspect exact active/selected/hovered hitboxes live.
- **Direct Battle Target Selection**: hovering or clicking enemies (`UITargetList`) or allies (`UIUnitList`) during single-target selection now moves the battle cursor directly to that target and confirms cleanly on click, with safe step-guarding against dead/unreachable slots.
- **Zero Hover vs Keyboard/Gamepad Fighting**: gated hover updates on `MouseMovedThisFrame` across Dialogue Choices and all Turn-Based Battle panels so keyboard/gamepad focus never snaps back to a stationary cursor.
- **Fixed `Escape` Double-Action in Shops/Menus**: pressing `Escape` inside active UI screens (`ItemShopPurchaseWindow`, `UIRuneShopPurchaseWindow`, `ItemWarehouseSellWindow`, etc.) now strictly triggers `UICancel` without double-firing `UIOption`.
- **Disabled & Inactive UI Guards**: `DialogSelector` now skips disabled/non-selectable `SelectorButton`s (`!IsEnable || !Selectable`), `ScrollList` enforces `EnableUpdate` + `CanvasGroup` visibility, Title Screen skips background hits when dialogs are open, and `OptionSecondaryMenu` now supports exact control-zone clicks (toggles, selectors, sliders) plus Title difficulty selection (`OnUpdateTitleOnly`).
- **Post-UI Cooldown & Focus-Regain Guard**: prevents stray Left/Right clicks when closing a menu/dialog/Rebind UI or Alt-Tabbing back into the window from firing field interact or camera drag.
- **Live Refresh, Async Sprite Fix & Memory Leak Fix**: toggling EN/ES in `F8` now updates the injected Options menu button label immediately; switched `UIKeyIcon.UpdateKeyIcon` and `KeyHelpUnit.UpdateIconImage` hooks to `Prefix` (preventing vanilla async Addressables sprite loads from overwriting custom KBM keycaps 1 frame later); fixed unbounded dictionary growth in `KeyIconPatches` and added live config-change refresh to `KeyHelpUnit`.

## [1.0.1 — Bilingual EN/ES Selector & Clean Build] — 2026-11-25
- Added **English / Spanish (`Auto` / `English` / `Spanish`) language selector** directly in the top bar of the in-game settings panel (`F8` / Options menu) and in `BepInEx\config\EiyudenKBM.cfg` (`Language`), auto-detecting system language (`Auto`: Spanish on Spanish OS, English everywhere else).
- Localized the injected Options menu button (`Keyboard & Mouse Controls` / `Controles (Teclado y Ratón)`) and all key/mouse labels.
- Disabled unused `<AllowUnsafeBlocks>` flag in `.csproj` for a cleaner IL binary (helps reduce antivirus heuristic false positives).

## [1.0.0 — Completo: Cámara, Diálogos, Combate por Turnos, Mapa e Iconos] — 2026-11-25
- **Exploración y Cámara (`CameraAndMapPatches`)**: rotación suave de cámara arrastrando con el botón de ratón configurado (por defecto `Clic Derecho`, admite `MouseMiddle`, `Mouse4`, `Mouse5`) con sensibilidad e inversión X/Y ajustables, más giro rápido con `Q`/`E` en campo.
- **Mapa (`CameraAndMapPatches`)**: arrastrar el mapa con `Clic Izquierdo`, desplazamiento con `WASD` + Flechas y zoom con rueda del ratón o `+`/`-`.
- **Diálogos y Escenas (`DialogPatches`)**: `Clic Izquierdo` o `Espacio` para avanzar/completar texto, hover + clic o teclas `1`–`4` para elecciones de diálogo, mantener `Escape`/`Clic Derecho` para saltar cinemáticas, y clic para cerrar tutoriales, alertas y resultados de combate.
- **Combate por Turnos (`BattlePatches`)**: navegación completa con ratón (hover + clic izq. + clic der. + rueda) y atajos numéricos `1`–`6` en comandos principales (Luchar/Auto/Huir/Apoyo), comandos de personaje (Atacar/Defender/Runa/Objeto/Combo), habilidades, objetos, confirmaciones y selección de objetivos.
- **Iconos Dinámicos en Pantalla (`KeyIconPatches`)**: genera en tiempo real sprites nítidos de teclas y botones de ratón (`LMB`, `RMB`, `MMB`, `M4`, `M5`, `SPC`, `ESC`, `TAB`, etc.) en `UIKeyIcon` y `KeyHelpUnit` cuando juegas con teclado/ratón, actualizándose al instante al reasignar controles y devolviendo los iconos de Xbox/PS al tocar un mando.

## [0.2.0 — Slice 2: Menús, Pausa y Ajustes de Reasignación] — 2026-11-25
- Capa de entrada unificada (`KeyBindingSystem`) con soporte completo para teclado y 5 botones de ratón (`MouseLeft`, `MouseRight`, `MouseMiddle`, `Mouse4`, `Mouse5`), sin simular pulsaciones del SO.
- Parches Harmony aislados en `InputManager.CheckAction`, `CheckLeftMoveAction`, `CheckSystemUILeftMove` y `CheckDevice` (cambio dinámico Teclado/Ratón ↔ Mando incluso con mando conectado).
- Soporte de ratón (hover + clic izq. + clic der. + rueda) en pantalla de Título (`UI.Title.SelectState`), menús `DialogSelector` (Pausa, Opciones, confirmaciones), `OptionSecondaryMenu` (toggles/selectores/sliders), `ScrollList` (Guardar/Cargar, listas) y carrusel `MainMenu`.
- Nuevo apartado **"Controles (Teclado y Ratón)"** integrado directamente dentro de **Opciones / Ajustes** del juego (además de tecla rápida `F8`), con captura interactiva de teclado y ratón (incl. `Mouse4` y `Mouse5`), selector de modo de cursor, sensibilidad de cámara y guardado/recarga en caliente en `BepInEx\config\EiyudenKBM.cfg`.

## [0.1.0 — Slice 1: Base, Estabilidad y Diagnóstico] — 2026-11-25
- Backup completo del juego y de las partidas guardadas antes de instalar BepInEx.
- Instalación de BepInEx 6.0.0-be.793 (`Unity.IL2CPP-win-x64`).
- Proyecto compilable C# (`net6.0`) con `build.bat`, `instalar_mod.bat` y `desinstalar_mod.bat`.
- Modo Seguro automático (`SafeModeGuard`): si un arranque no llega a completarse limpiamente, el mod se desactiva automáticamente en el siguiente inicio y deja constancia en el log.
- Archivo de configuración único `BepInEx\config\EiyudenKBM.cfg` con interruptor general `Enabled`, modo de cursor y todos los bindings de teclado y ratón (incluyendo `MouseLeft`, `MouseRight`, `MouseMiddle`, `Mouse4`, `Mouse5`).
- Registro detallado de diagnóstico en arranque (`EiyudenKBM.log` + `BepInEx\LogOutput.log`).
