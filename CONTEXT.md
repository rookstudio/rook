# Rook module execution

Status: proposed vocabulary · Owner: rook · Read next: [Module isolation](docs/module-sandbox.md)

These terms distinguish the origin of a Rook package, the code allowed to run and the actions a user authorizes.

## Language

### Release member
An exact part of the launcher release that its publisher has explicitly authorized to run with launcher privileges.
_Avoid_ using "bundled" as evidence of this authority.

### Guest
Executable module code admitted for confined execution. Official and community publishers can both supply guests.

### Principal
The identity to which Rook attributes an operation, including the installation, profile, package owner and exact package revision.
_Avoid_ using a command name, local identity or account as the principal.

### Contribution
A feature a module offers, such as a command or a sorting provider. Offering a feature confers no permission to perform an outside action.

### Permission request
The maximum access an operation asks for, including the resources, purpose and limits.

### Grant
A revocable decision allowing a principal a subset of a request. A grant can be narrower than the feature that uses it.

### Approval
A person's or administrator's authorization of one specific plan under an existing grant.
_Avoid_ treating a general preference or prior installation as approval.

### Handoff
An approved transition to an independently trusted program or store outside module confinement. Its effects may outlive Rook.

### Catalog generation
An immutable, host-published index of validated declarations, ownership and resolved routes.
It can describe a disabled feature. A catalog entry grants no right to invoke it.

### Read model
Host-maintained data for a particular view, scoped to a profile and its authorized readers.
It records the source revision, observation time and freshness. A displayed value cannot authorize an effect.

### Activation
The first execution of module code for a requested operation, including loading a module initializer
or instantiating a component. Counting only command handlers misses work during discovery.

### Invocation
One bounded execution of one export for one principal. It may make several broker requests.
A delegated provider receives its own invocation and worker.

### Reserved worker
An optional, confined runtime that has received only release-owned bootstrap data. Assignment
to an invocation is irreversible. A worker that has seen a package can never become reserved again.
