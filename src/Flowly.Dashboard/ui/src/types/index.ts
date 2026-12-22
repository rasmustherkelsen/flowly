export interface JobInfo {
  jobIdentifier: string;
  jobTypeName: string;
  description: string;
  currentState: 'Created' | 'Started' | 'Completed' | 'Failed';
  created: string;
  started: string | null;
  completed: string | null;
  faultReason: string | null;
  retryAttempt: number;
  submittedBy: string | null;
  correlationId: string | null;
}

export interface JobGroupInfo {
  correlationId: string;
  jobTypeName: string;
  firstCreated: string;
  createdCount: number;
  startedCount: number;
  completedCount: number;
  failedCount: number;
  totalCount: number;
}

export interface RecurringJobInfo {
  jobId: string;
  jobTypeName: string;
  description: string;
  cronExpression: string;
  created: string;
  lastStarted: string | null;
  lastCompleted: string | null;
  enabled: boolean;
}

export interface DeadLetter {
  messageId: string;
  providerName: string | null;
  queueName: string;
  subscriptionName: string | null;
  messageBody: string;
  messageProperties: string;
  deadLetteredAt: string;
  deadLetterReason: string | null;
  deadLetterErrorDescription: string | null;
  status: 'Pending' | 'Requeued' | 'Discarded';
  requeuedAt: string | null;
  requeuedBy: string | null;
  replacementMessageBody: string | null;
}

export interface SubmitterInfo {
  typeName: string;
  queueOrTopic: string;
  kind: 'message' | 'event' | 'call' | 'job';
  schema: string;
}

export interface BulkDeadLetterFailure {
  messageId: string;
  error: string;
}

export interface BulkDeadLetterResult {
  succeeded: string[];
  failed: BulkDeadLetterFailure[];
}

export interface PendingDeadLetterIdsResponse {
  messageIds: string[];
  totalCount: number;
}

export interface DashboardConfig {
  title: string;
  pathPrefix: string;
  hasJobs: boolean;
  hasDeadLetters: boolean;
  hasSubmitters: boolean;
  allowRemovalOfScheduledJobs: boolean;
  authEnabled?: boolean;
  canSubmit?: boolean;
  logoutUrl?: string;
}
