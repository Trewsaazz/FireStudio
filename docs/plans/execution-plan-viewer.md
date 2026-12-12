# Fix debugger bug #12, then add the execution plan viewer

## 1. Fix the Context variables heading

- Give the debugger’s **Context variables** header a `TextBlock` that uses the dynamic `Brush.Text.Primary` resource. Keep the existing Expander behavior and keyboard access.
- Extend the existing debugger render test to check the rendered header foreground in every shipped theme. Mark bug #12 resolved after the regression test passes.

## 2. Add Query → Explain Plan

- Add **Explain Plan** to the SQL editor toolbar and Query menu. Use the existing SQL splitter to explain one selected statement or the statement at the caret. Show a clear message for an empty selection, multiple statements, or a client-side script command. Enable the action for connected SQL tabs with no run in progress.
- Add a `GetExecutionPlan` operation through Core, Bridge, and `IDatabaseSession`. Reuse the SQL checker’s separate session to prepare the statement in a read-only transaction, retrieve both plan formats through Firebird’s statement API, release the statement, and roll back. The viewer performs no SQL execution and leaves the editor’s transaction and results alone.
- Open a themed **Estimated Execution Plan** dialog with loading, error, and no-plan states. Show the detailed plan by default, offer the compact plan when available, and let users copy either format. Summarize full table scans and index operations separately, including full index scans. Preserve Firebird’s original text so unfamiliar operators remain visible. Use the compact text alone if Firebird supplies only that format. [Firebird 3 plan reference](https://firebirdsql.org/file/documentation/chunk/en/refdocs/fblangref30/fblangref30-dml.html) · [Firebird 5 plan reference](https://firebirdsql.org/file/documentation/html/en/refdocs/fblangref50/firebird-50-language-reference.html)
- On dialog close, tab close, or disconnect, cancel work waiting for the checker session and discard late results from an in-flight prepare. Show Firebird’s preparation errors inside the dialog.

## Verification and closeout

- Test on temporary databases with embedded Firebird 3 and 5. Cover full table scans, indexed access, invalid SQL, and a prepared `UPDATE` that leaves the data unchanged. Test statement selection, disconnected tabs, late completion, existing results and transaction preservation, and dialog rendering in light and dark themes.
- Verify bug #12 before starting the viewer. After both changes, run `eng\build.cmd Debug x64` and `./eng/run-tests.ps1 -Configuration Debug`, inspect the final diff, and refresh the code graph. The planning probe was denied access when creating a temporary database, so live plan retrieval still needs verification.
- Use a dedicated branch for implementation. Update the architecture and project layout docs and tick the plan viewer roadmap item after verification. Keep the debugger’s outstanding verification visible before Phase 3.
