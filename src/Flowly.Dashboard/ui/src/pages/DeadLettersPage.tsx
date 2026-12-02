import { useCallback, useEffect, useState } from 'react';
import {
  Alert, Box, Button, Card, Chip, CircularProgress, Dialog, DialogActions, DialogContent,
  DialogContentText, DialogTitle, IconButton, Pagination, Snackbar, Table, TableBody,
  TableCell, TableContainer, TableHead, TableRow, TextField, Tooltip, Typography,
} from '@mui/material';
import ReplayIcon from '@mui/icons-material/Replay';
import DeleteOutlineIcon from '@mui/icons-material/DeleteOutlined';
import VisibilityOutlinedIcon from '@mui/icons-material/VisibilityOutlined';
import { DeadLetterStatusChip } from '../components/StatusChip';
import PageHeader from '../components/PageHeader';
import { useAutoRefresh } from '../hooks/useAutoRefresh';
import { useCanSubmit } from '../hooks/useCanSubmit';
import { formatDate, tryPrettyPrint } from '../lib/formatters';
import type { DeadLetter } from '../types';

const PAGE_SIZE = 20;
const STATUSES = ['', 'Pending', 'Requeued'];

interface DeadLetterPage { items: DeadLetter[]; total: number; }

interface Confirm { action: 'requeue' | 'discard'; messageId: string; queueName: string; messageBody: string; }

function isJson(value: string): boolean {
  try {
    JSON.parse(value);
    return true;
  } catch {
    return false;
  }
}

const bodyBoxSx = { fontFamily: 'monospace', fontSize: '0.8rem', whiteSpace: 'pre-wrap', wordBreak: 'break-all', bgcolor: 'action.hover', borderRadius: 1, p: 1.5, mb: 3, maxHeight: 300, overflow: 'auto' } as const;

export default function DeadLettersPage() {
  const canSubmit = useCanSubmit();
  const [filter, setFilter] = useState('');
  const [page, setPage] = useState(1);
  const [confirm, setConfirm] = useState<Confirm | null>(null);
  const [editedBody, setEditedBody] = useState('');
  const [actionLoading, setActionLoading] = useState(false);
  const [toast, setToast] = useState<{ message: string; severity: 'success' | 'error' } | null>(null);
  const [inspecting, setInspecting] = useState<DeadLetter | null>(null);

  const fetchFn = useCallback(async (): Promise<DeadLetterPage | null> => {
    const params = new URLSearchParams({ skip: String((page - 1) * PAGE_SIZE), take: String(PAGE_SIZE) });
    if (filter) params.set('status', filter);
    const res = await fetch(`api/dead-letters?${params}`);
    if (!res.ok) {
      if (res.status === 404) return null;
      throw new Error(`HTTP ${res.status}`);
    }
    const items = await res.json() as DeadLetter[];
    const total = Number(res.headers.get('X-Total-Count') ?? items.length);
    return { items, total };
  }, [filter, page]);

  const { data, loading, error, refresh } = useAutoRefresh(fetchFn, 10000);

  const items = data?.items ?? [];
  const total = data?.total ?? 0;
  const totalPages = Math.ceil(total / PAGE_SIZE);

  useEffect(() => {
    if (data && totalPages > 0 && page > totalPages) setPage(totalPages);
  }, [data, totalPages, page]);

  const openConfirm = (action: 'requeue' | 'discard', dl: DeadLetter) => {
    setEditedBody(tryPrettyPrint(dl.messageBody));
    setConfirm({ action, messageId: dl.messageId, queueName: dl.queueName, messageBody: dl.messageBody });
  };

  const originalBody = confirm ? tryPrettyPrint(confirm.messageBody) : '';
  const bodyChanged = editedBody !== originalBody;
  const bodyError = !bodyChanged || confirm?.action !== 'requeue' ? null
    : editedBody.trim() === '' ? 'The message body must not be empty.'
    : isJson(confirm.messageBody) && !isJson(editedBody) ? 'The stored body is JSON, so the corrected body must be valid JSON.'
    : null;

  const handleConfirm = async () => {
    if (!confirm) return;
    setActionLoading(true);
    try {
      const method = confirm.action === 'discard' ? 'DELETE' : 'POST';
      const sendsBody = confirm.action === 'requeue' && bodyChanged;
      const res = await fetch(`api/dead-letters/${encodeURIComponent(confirm.messageId)}/${confirm.action}`, {
        method,
        ...(sendsBody ? { headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ messageBody: editedBody }) } : {}),
      });
      if (!res.ok) {
        const detail = res.status === 400 ? (await res.text()).trim() : '';
        throw new Error(detail || `HTTP ${res.status}`);
      }
      setToast({ message: `Message ${confirm.action === 'requeue' ? 'requeued' : 'discarded'} successfully`, severity: 'success' });
      setConfirm(null);
      await refresh();
    } catch (e) {
      setToast({ message: e instanceof Error ? e.message : 'Action failed', severity: 'error' });
    } finally {
      setActionLoading(false);
    }
  };

  return (
    <Box>
      <PageHeader
        title="Dead Letters"
        filterValue={filter}
        filterOptions={STATUSES}
        onFilterChange={(f) => { setFilter(f); setPage(1); }}
        loading={loading}
        onRefresh={refresh}
        totalCount={total}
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
                  <TableCell>Queue</TableCell>
                  <TableCell>Reason</TableCell>
                  <TableCell>Error</TableCell>
                  <TableCell>Status</TableCell>
                  <TableCell>Dead-lettered</TableCell>
                  <TableCell>Requeued</TableCell>
                  <TableCell align="right">Actions</TableCell>
                </TableRow>
              </TableHead>
              <TableBody>
                {items.length === 0 && (
                  <TableRow>
                    <TableCell colSpan={7} align="center" sx={{ py: 4, color: 'text.secondary' }}>
                      {data === null ? 'Dead letter tracking is not configured' : 'No dead letters found'}
                    </TableCell>
                  </TableRow>
                )}
                {items.map((dl) => (
                  <TableRow key={dl.messageId} hover>
                    <TableCell>
                      <Typography variant="body2" sx={{ fontWeight: 500 }}>{dl.queueName}</Typography>
                      {dl.providerName && <Typography variant="caption" color="text.secondary">{dl.providerName}</Typography>}
                    </TableCell>
                    <TableCell>
                      <Typography variant="body2" sx={{ maxWidth: 160, overflow: 'hidden', textOverflow: 'ellipsis', whiteSpace: 'nowrap' }}>
                        {dl.deadLetterReason ?? '—'}
                      </Typography>
                    </TableCell>
                    <TableCell>
                      {dl.deadLetterErrorDescription ? (
                        <Tooltip title={dl.deadLetterErrorDescription}>
                          <Typography variant="body2" sx={{ maxWidth: 200, overflow: 'hidden', textOverflow: 'ellipsis', whiteSpace: 'nowrap', cursor: 'help' }}>
                            {dl.deadLetterErrorDescription}
                          </Typography>
                        </Tooltip>
                      ) : <Typography variant="body2" color="text.disabled">—</Typography>}
                    </TableCell>
                    <TableCell>
                      <Box sx={{ display: 'flex', gap: 0.5, alignItems: 'center' }}>
                        <DeadLetterStatusChip status={dl.status} />
                        {dl.replacementMessageBody != null && <Chip size="small" variant="outlined" label="Body replaced" />}
                      </Box>
                    </TableCell>
                    <TableCell><Typography variant="body2" sx={{ whiteSpace: 'nowrap' }}>{formatDate(dl.deadLetteredAt)}</Typography></TableCell>
                    <TableCell>
                      {dl.requeuedAt ? (
                        <Tooltip title={dl.requeuedBy ? `by ${dl.requeuedBy}` : ''}>
                          <Typography variant="body2" sx={{ whiteSpace: 'nowrap', cursor: dl.requeuedBy ? 'help' : 'default' }}>
                            {formatDate(dl.requeuedAt)}
                          </Typography>
                        </Tooltip>
                      ) : <Typography variant="body2" color="text.disabled">—</Typography>}
                    </TableCell>
                    <TableCell align="right">
                      <Box sx={{ display: 'flex', gap: 0.5, justifyContent: 'flex-end' }}>
                        <Tooltip title="Inspect payload">
                          <IconButton size="small" onClick={() => setInspecting(dl)}>
                            <VisibilityOutlinedIcon fontSize="small" />
                          </IconButton>
                        </Tooltip>
                        {dl.status === 'Pending' && (
                          <>
                            <Tooltip title={canSubmit ? 'Requeue' : 'You do not have permission to requeue messages'}>
                              <span>
                                <IconButton size="small" color="primary" disabled={!canSubmit} onClick={() => openConfirm('requeue', dl)}>
                                  <ReplayIcon fontSize="small" />
                                </IconButton>
                              </span>
                            </Tooltip>
                            <Tooltip title={canSubmit ? 'Discard' : 'You do not have permission to discard messages'}>
                              <span>
                                <IconButton size="small" color="error" disabled={!canSubmit} onClick={() => openConfirm('discard', dl)}>
                                  <DeleteOutlineIcon fontSize="small" />
                                </IconButton>
                              </span>
                            </Tooltip>
                          </>
                        )}
                      </Box>
                    </TableCell>
                  </TableRow>
                ))}
              </TableBody>
            </Table>
          </TableContainer>
        )}
      </Card>

      {totalPages > 1 && (
        <Box sx={{ display: 'flex', justifyContent: 'center', mt: 3 }}>
          <Pagination count={totalPages} page={page} onChange={(_, p) => setPage(p)} color="primary" />
        </Box>
      )}

      <Dialog open={!!confirm} onClose={() => !actionLoading && setConfirm(null)} maxWidth={confirm?.action === 'requeue' ? 'md' : 'sm'} fullWidth={confirm?.action === 'requeue'}>
        <DialogTitle>{confirm?.action === 'requeue' ? 'Requeue message?' : 'Discard message?'}</DialogTitle>
        <DialogContent>
          <DialogContentText>
            {confirm?.action === 'requeue'
              ? `The message will be sent back to "${confirm?.queueName}" for processing.`
              : `The message from "${confirm?.queueName}" will be permanently deleted.`}
          </DialogContentText>
          {confirm?.action === 'requeue' && (
            <TextField
              label="Message body"
              helperText={bodyError ?? (bodyChanged
                ? 'The corrected body is sent instead of the stored one; the stored body is kept in the dead letter record.'
                : 'Edit the body to correct it before it is requeued, or leave it unchanged to requeue the stored body.')}
              error={!!bodyError}
              value={editedBody}
              onChange={(e) => setEditedBody(e.target.value)}
              disabled={actionLoading}
              multiline
              minRows={6}
              maxRows={18}
              fullWidth
              margin="normal"
              slotProps={{ htmlInput: { style: { fontFamily: 'monospace', fontSize: '0.8rem' } } }}
            />
          )}
        </DialogContent>
        <DialogActions>
          <Button onClick={() => setConfirm(null)} disabled={actionLoading}>Cancel</Button>
          <Button
            onClick={handleConfirm}
            color={confirm?.action === 'discard' ? 'error' : 'primary'}
            variant="contained"
            disabled={actionLoading || !!bodyError}
            startIcon={actionLoading ? <CircularProgress size={16} color="inherit" /> : undefined}
          >
            {confirm?.action === 'requeue' ? 'Requeue' : 'Discard'}
          </Button>
        </DialogActions>
      </Dialog>

      <Dialog open={!!inspecting} onClose={() => setInspecting(null)} maxWidth="md" fullWidth>
        <DialogTitle>Payload — {inspecting?.queueName}</DialogTitle>
        <DialogContent dividers>
          <Typography variant="overline" color="text.secondary" sx={{ display: 'block' }} gutterBottom>Message Body</Typography>
          <Box component="pre" sx={{ fontFamily: 'monospace', fontSize: '0.8rem', whiteSpace: 'pre-wrap', wordBreak: 'break-all', bgcolor: 'action.hover', borderRadius: 1, p: 1.5, mb: 3, maxHeight: 300, overflow: 'auto' }}>
            {inspecting ? tryPrettyPrint(inspecting.messageBody) : ''}
          </Box>
          {inspecting?.replacementMessageBody != null && (
            <>
              <Typography variant="overline" color="text.secondary" sx={{ display: 'block' }} gutterBottom>Replacement Body (requeued instead of the message body)</Typography>
              <Box component="pre" sx={bodyBoxSx}>
                {tryPrettyPrint(inspecting.replacementMessageBody)}
              </Box>
            </>
          )}
          <Typography variant="overline" color="text.secondary" sx={{ display: 'block' }} gutterBottom>Message Properties</Typography>
          <Box component="pre" sx={{ fontFamily: 'monospace', fontSize: '0.8rem', whiteSpace: 'pre-wrap', wordBreak: 'break-all', bgcolor: 'action.hover', borderRadius: 1, p: 1.5, maxHeight: 200, overflow: 'auto' }}>
            {inspecting ? tryPrettyPrint(inspecting.messageProperties) : ''}
          </Box>
        </DialogContent>
        <DialogActions>
          <Button onClick={() => setInspecting(null)}>Close</Button>
        </DialogActions>
      </Dialog>

      <Snackbar open={!!toast} autoHideDuration={4000} onClose={() => setToast(null)} anchorOrigin={{ vertical: 'bottom', horizontal: 'center' }}>
        <Alert severity={toast?.severity} onClose={() => setToast(null)} variant="filled">{toast?.message}</Alert>
      </Snackbar>
    </Box>
  );
}
