import { useCallback, useState } from 'react';
import {
  Alert, Box, Button, Card, Chip, CircularProgress, Dialog, DialogActions, DialogContent,
  DialogContentText, DialogTitle, IconButton, Snackbar, Table, TableBody,
  TableCell, TableContainer, TableHead, TableRow, Tooltip, Typography,
} from '@mui/material';
import DeleteOutlineIcon from '@mui/icons-material/DeleteOutlined';
import PlayArrowIcon from '@mui/icons-material/PlayArrow';
import PageHeader from '../components/PageHeader';
import { useAutoRefresh } from '../hooks/useAutoRefresh';
import { useCanSubmit } from '../hooks/useCanSubmit';
import { useConfig } from '../hooks/useConfig';
import { formatDate } from '../lib/formatters';
import type { RecurringJobInfo } from '../types';

export default function RecurringJobsPage() {
  const canSubmit = useCanSubmit();
  const config = useConfig();
  const allowRemoval = config?.allowRemovalOfScheduledJobs === true;
  const [triggering, setTriggering] = useState<string | null>(null);
  const [toast, setToast] = useState<string | null>(null);
  const [removal, setRemoval] = useState<RecurringJobInfo | null>(null);
  const [removing, setRemoving] = useState(false);

  const fetchFn = useCallback(async () => {
    const res = await fetch('api/recurring-jobs');
    if (!res.ok) {
      if (res.status === 404) return [] as RecurringJobInfo[];
      throw new Error(`HTTP ${res.status}`);
    }
    return res.json() as Promise<RecurringJobInfo[]>;
  }, []);

  const { data, loading, error, refresh } = useAutoRefresh(fetchFn, 5000);

  const runNow = async (jobId: string) => {
    setTriggering(jobId);
    try {
      const res = await fetch(`api/recurring-jobs/${jobId}/trigger`, { method: 'POST' });
      if (!res.ok) {
        setToast(`Failed to trigger job (HTTP ${res.status}).`);
        return;
      }
      await refresh();
    } finally {
      setTriggering(null);
    }
  };

  const remove = async () => {
    if (!removal) return;
    setRemoving(true);
    try {
      const res = await fetch(`api/recurring-jobs/${removal.jobId}`, { method: 'DELETE' });
      if (!res.ok) {
        setToast(`Failed to remove job (HTTP ${res.status}).`);
        return;
      }
      setRemoval(null);
      await refresh();
    } finally {
      setRemoving(false);
    }
  };

  return (
    <Box>
      <PageHeader
        title="Recurring Jobs"
        loading={loading}
        onRefresh={refresh}
        totalCount={data?.length}
      />

      {error && <Alert severity="error" sx={{ mb: 2 }}>{error}</Alert>}

      <Card>
        {loading && !data ? (
          <Box sx={{ display: 'flex', justifyContent: 'center', p: 6 }}><CircularProgress /></Box>
        ) : (
          <TableContainer>
            <Table size="small">
              <TableHead>
                <TableRow>
                  <TableCell>Description</TableCell>
                  <TableCell>Type</TableCell>
                  <TableCell>Schedule</TableCell>
                  <TableCell>Last Started</TableCell>
                  <TableCell>Last Completed</TableCell>
                  <TableCell />
                </TableRow>
              </TableHead>
              <TableBody>
                {(data ?? []).length === 0 && (
                  <TableRow>
                    <TableCell colSpan={6} align="center" sx={{ py: 4, color: 'text.secondary' }}>
                      {data === null ? 'Job tracking is not configured' : 'No recurring jobs found'}
                    </TableCell>
                  </TableRow>
                )}
                {(data ?? []).map((job) => (
                  <TableRow key={job.jobId} hover>
                    <TableCell>
                      <Typography variant="body2" component="span" sx={{ fontWeight: 500 }}>{job.description || job.jobTypeName}</Typography>
                      {!job.enabled && <Chip label="Disabled" size="small" sx={{ ml: 1 }} />}
                    </TableCell>
                    <TableCell><Typography variant="body2">{job.jobTypeName}</Typography></TableCell>
                    <TableCell><Typography variant="body2" sx={{ whiteSpace: 'nowrap', fontFamily: 'monospace' }}>{job.cronExpression}</Typography></TableCell>
                    <TableCell><Typography variant="body2" sx={{ whiteSpace: 'nowrap' }}>{formatDate(job.lastStarted)}</Typography></TableCell>
                    <TableCell><Typography variant="body2" sx={{ whiteSpace: 'nowrap' }}>{formatDate(job.lastCompleted)}</Typography></TableCell>
                    <TableCell align="right">
                      <Tooltip title={!canSubmit ? 'You do not have permission to trigger jobs' : !job.enabled ? 'Job is disabled' : 'Run now'}>
                        <span>
                          <IconButton size="small" onClick={() => runNow(job.jobId)} disabled={triggering === job.jobId || !canSubmit || !job.enabled}>
                            {triggering === job.jobId ? <CircularProgress size={16} /> : <PlayArrowIcon fontSize="small" />}
                          </IconButton>
                        </span>
                      </Tooltip>
                      {allowRemoval && (
                        <Tooltip title={canSubmit ? 'Remove' : 'You do not have permission to remove jobs'}>
                          <span>
                            <IconButton size="small" color="error" onClick={() => setRemoval(job)} disabled={!canSubmit}>
                              <DeleteOutlineIcon fontSize="small" />
                            </IconButton>
                          </span>
                        </Tooltip>
                      )}
                    </TableCell>
                  </TableRow>
                ))}
              </TableBody>
            </Table>
          </TableContainer>
        )}
      </Card>

      <Dialog open={!!removal} onClose={() => !removing && setRemoval(null)} maxWidth="sm">
        <DialogTitle>Remove recurring job?</DialogTitle>
        <DialogContent>
          <DialogContentText>
            {`"${removal?.description || removal?.jobTypeName}" and its history will be deleted. Remove only a job whose handler no longer exists: a service that still registers it adds it again when it starts.`}
          </DialogContentText>
        </DialogContent>
        <DialogActions>
          <Button onClick={() => setRemoval(null)} disabled={removing}>Cancel</Button>
          <Button color="error" variant="contained" onClick={remove} disabled={removing}>Remove</Button>
        </DialogActions>
      </Dialog>

      <Snackbar open={!!toast} autoHideDuration={4000} onClose={() => setToast(null)} anchorOrigin={{ vertical: 'bottom', horizontal: 'center' }}>
        <Alert severity="error" onClose={() => setToast(null)} variant="filled">{toast}</Alert>
      </Snackbar>
    </Box>
  );
}
