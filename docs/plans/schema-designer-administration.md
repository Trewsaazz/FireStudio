# Schema designer and administration

## 1. Database designer

Use the existing schema outline and table editors. Add a per-connection design document and a themed relationship canvas. Reverse-engineer user tables and every foreign key, including composite and self-referencing keys. The diagram needs a table navigator, inspector, automatic layout, movable cards and zoom. Open existing table forms from the diagram for the full range of schema changes. Allow users to add relationships visually and review generated DDL before applying it transactionally.

Acceptance includes a representative diagram with several connected tables, an isolated table, and a self-reference. Verify navigation, positioning, composite key order, SQL quoting, production confirmation, and refresh after committed changes. Exercise embedded Firebird 3 and 5.

## 2. Security administration

Keep server accounts and database authorization distinct. Build a single security document for listing accounts, editing profile and authentication options, and confirming drops. Show database roles, explicit grants, role membership, and access inherited through PUBLIC and roles. Display these paths as a diagram and let the user navigate to their source. Preview or confirm grant and revoke operations with the existing dialog service. Respect Firebird version differences and engine-side authority. Never include new passwords in user-visible errors or logs.

Acceptance covers account creation, edits and deletion, role creation and deletion, object and column grants, role membership, grant options, transitive membership where supported, and revocation without removing unrelated grants. Test with temporary security databases or an isolated Firebird instance.

## 3. Maintenance and server tools

Check the native Firebird Services API and packaged utilities before deciding the transport. Keep server-side paths separate from local paths. Add backup and restore, validation and repair, shutdown and online operations, and server properties and log viewing. Expose operation progress and report terminal Firebird results. Require confirmation for destructive maintenance and verify with disposable databases. Surface secondary file metadata and only offer file operations supported by Firebird. Inventory local installed instances and services, with status and supported controls. Keep the ability to bring a database online after its connection is closed.

Acceptance covers backup and restore round-trips, validation, a controlled close and reopen, status/log retrieval, multiple service entries, and clear unsupported-operation messages where the server version or connection mode imposes a limit.

## 4. Finish

Update the architecture, project layout and roadmap against implemented behavior. Refresh the code graph. Run the Visual Studio x64 solution build and both suites. For new UI, add STA coverage and review rendered snapshots. Inspect existing GitHub workflow failures if time permits. Only mark an item complete after verification.
