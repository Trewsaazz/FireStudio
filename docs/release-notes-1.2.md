# FireStudio 1.2 release notes

## SQL and PSQL editing

- **Multi-cursor editing.** Edit several places at once in SQL, procedures and triggers. Use **Ctrl+Alt+click** to add or remove a cursor, **Ctrl+Alt+Up/Down** to add one on a neighboring line, **Ctrl+Shift+M** to select the next matching occurrence, or **Ctrl+Shift+L** to select all matches. Type, paste, delete, indent or comment at all the cursors, and undo each edit in one step. Press **Esc** to return to a single cursor. **Alt+drag** selects a rectangular block of text.

## Startup and recovery

- **Safe-mode startup.** Run `FireStudio.exe --safe-mode` to open a fresh workspace if a previously restored tab prevents startup. Your previous workspace is protected for the next normal launch. Save any new SQL to a file before exiting safe mode.
- **More comfortable welcome text.** The multilingual first-launch messages use improved paragraph spacing.
