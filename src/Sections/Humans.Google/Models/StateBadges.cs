namespace Humans.Google.Models;

// View-only states for <status-badge>; colours are registered in Section.cs.
internal enum SyncOutcome { Ok, Failed }

internal enum DriftState { InSync, Drifted, Error }

internal enum FolderAccess { Inherited, Restricted }

internal enum AccountState { Active, Suspended }

internal enum TwoFactorState { Ready, NotSetUp }

internal enum MailboxState { Linked, NotPrimary, NoRecovery }
