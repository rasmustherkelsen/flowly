import { useCallback, useEffect, useState } from 'react';
import {
  Alert, Box, Button, Card, Checkbox, Chip, CircularProgress, Dialog, DialogActions, DialogContent,
  DialogContentText, DialogTitle, IconButton, Pagination, Snackbar, Table, TableBody,
  TableCell, TableContainer, TableHead, TableRow, TextField, Toolbar, Tooltip, Typography,
} from '@mui/material';
import { alpha } from '@mui/material/styles';
import ReplayIcon from '@mui/icons-material/Replay';
import DeleteOutlineIcon from '@mui/icons-material/DeleteOutlined';
import VisibilityOutlinedIcon from '@mui/icons-material/VisibilityOutlined';
import { DeadLetterStatusChip } from '../components/StatusChip';
import PageHeader from '../components/PageHeader';
import { useAutoRefresh } from '../hooks/useAutoRefresh';
import { useCanSubmit } from '../hooks/useCanSubmit';
import { formatDate, tryPrettyPrint } from '../lib/formatters';
import type { BulkDeadLetterResult, DeadLetter, PendingDeadLetterIdsResponse } from '../types';

const PAGE_SIZE = 20;
const STATUSES = ['', 'Pending', 'Requeued'];

interface DeadLetterPage { items: DeadLetter[]; total: number; }

interface Confirm { action: 'requeue' | 'discard'; messageId: string; queueName: string; messageBody: string; }

interface BulkConfirm { action: 'requeue' | 'discard'; messageIds: string[]; }

function isJson(value: string): boolean {
  try {
    JSON.parse(value);
    return true;
  } catch {
    return false;
  }
}

async function readError(res: Response): Promise<string> {
  const text = (await res.text()).trim();
  try {
    const parsed = JSON.parse(text);
    return typeof parsed === 'string' ? parsed : text;
  } catch {
    return text;
  }
}

const bodyBoxSx = { fontFamily: 'monospace', fontSize: '0.8rem', whiteSpace: 'pre-wrap', wordBreak: 'break-all', bgcolor: 'action.hover', borderRadius: 1, p: 1.5, mb: 3, maxHeight: 300, overflow: 'auto' } as const;

export default function DeadLettersPage() {
  const canSubmit = useCanSubmit();
  const [filter, setFilter] = useState('');
  const [page, setPage] = useState(1);
  const [confirm, setConfirm] = useState<Confirm | null>(null);
  const [bulkConfirm, setBulkConfirm] = useState<BulkConfirm | null>(null);
  const [editedBody, setEditedBody] = useState('');
  const [actionLoading, setActionLoading] = useState(false);
  const [toast, setToast] = useState<{ message: string; severity: 'success' | 'warning' | 'error' } | null>(null);
  const [inspecting, setInspecting] = useState<DeadLetter | null>(null);
  const [selectedIds, setSelectedIds] = useState<Set<string>>(() => new Set());
  const [lastClickedId, setLastClickedId] = useState<string | null>(null);
  const [selectingAllPending, setSelectingAllPending] = useState(false);
  const [allPendingTotal, setAllPendingTotal] = useState<number | null>(null);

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

  useEffect(() => {
    if (data === null) {
      setSelectedIds((prev) => (prev.size === 0 ? prev : new Set()));
      setAllPendingTotal(null);
      return;
    }
    if (!data) return;
    const nonPendingIds = new Set(data.items.filter((dl) => dl.status !== 'Pending').map((dl) => dl.messageId));
    if (nonPendingIds.size === 0) return;
    setSelectedIds((prev) => {
      let changed = false;
      for (const id of nonPendingIds) {
        if (prev.has(id)) {
          changed = true;
          break;
        }
      }
      if (!changed) return prev;
      const next = new Set(prev);
      for (const id of nonPendingIds) next.delete(id);
      return next;
    });
  }, [data]);

  const pendingItems = items.filter((dl) => dl.status === 'Pending');
  const selectedPendingOnPage = pendingItems.filter((dl) => selectedIds.has(dl.messageId)).length;
  const allPagePendingSelected = pendingItems.length > 0 && selectedPendingOnPage === pendingItems.length;
  const somePagePendingSelected = selectedPendingOnPage > 0 && selectedPendingOnPage < pendingItems.length;
  const showSelectAllPending =
    allPagePendingSelected &&
    totalPages > 1 &&
    filter !== 'Requeued' &&
    allPendingTotal === null &&
    (filter !== 'Pending' || selectedIds.size < total);

  const clearSelection = () => {
    setSelectedIds(new Set());
    setLastClickedId(null);
    setAllPendingTotal(null);
  };

  const toggleSelectPage = () => {
    setAllPendingTotal(null);
    setSelectedIds((prev) => {
      const next = new Set(prev);
      if (allPagePendingSelected) {
        for (const dl of pendingItems) next.delete(dl.messageId);
      } else {
        for (const dl of pendingItems) next.add(dl.messageId);
      }
      return next;
    });
  };

  const toggleSelectOne = (messageId: string, shiftKey: boolean) => {
    setAllPendingTotal(null);
    setSelectedIds((prev) => {
      const next = new Set(prev);
      if (shiftKey && lastClickedId) {
        const pendingIds = pendingItems.map((dl) => dl.messageId);
        const start = pendingIds.indexOf(lastClickedId);
        const end = pendingIds.indexOf(messageId);
        if (start !== -1 && end !== -1) {
          const shouldSelect = !prev.has(messageId);
          const [from, to] = start < end ? [start, end] : [end, start];
          for (let i = from; i <= to; i++) {
            if (shouldSelect) next.add(pendingIds[i]);
            else next.delete(pendingIds[i]);
          }
          return next;
        }
      }
      if (next.has(messageId)) next.delete(messageId);
      else next.add(messageId);
      return next;
    });
    setLastClickedId(messageId);
  };

  const handleSelectAllPending = async () => {
    setSelectingAllPending(true);
    try {
      const res = await fetch('api/dead-letters/pending-ids');
      if (!res.ok) throw new Error(`HTTP ${res.status}`);
      const result = await res.json() as PendingDeadLetterIdsResponse;
      setSelectedIds(new Set(result.messageIds));
      setAllPendingTotal(result.totalCount);
    } catch (e) {
      setToast({ message: e instanceof Error ? e.message : 'Failed to select all pending messages', severity: 'error' });
    } finally {
      setSelectingAllPending(false);
    }
  };

  const openConfirm = (action: 'requeue' | 'discard', dl: DeadLetter) => {
    setEditedBody(tryPrettyPrint(dl.messageBody));
    setConfirm({ action, messageId: dl.messageId, queueName: dl.queueName, messageBody: dl.messageBody });
  };

  const openBulkAction = (action: 'requeue' | 'discard') => {
    if (selectedIds.size === 0) return;
    if (selectedIds.size === 1) {
      const [onlyId] = selectedIds;
      const single = items.find((dl) => dl.messageId === onlyId);
      if (single) {
        openConfirm(action, single);
        return;
      }
    }
    setBulkConfirm({ action, messageIds: Array.from(selectedIds) });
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
        const detail = res.status === 400 || res.status === 404 || res.status === 409 ? await readError(res) : '';
        throw new Error(detail || `HTTP ${res.status}`);
      }
      setSelectedIds((prev) => {
        if (!prev.has(confirm.messageId)) return prev;
        const next = new Set(prev);
        next.delete(confirm.messageId);
        return next;
      });
      setToast({ message: `Message ${confirm.action === 'requeue' ? 'requeued' : 'discarded'} successfully`, severity: 'success' });
      setConfirm(null);
      await refresh();
    } catch (e) {
      setToast({ message: e instanceof Error ? e.message : 'Action failed', severity: 'error' });
    } finally {
      setActionLoading(false);
    }
  };

  const handleBulkConfirm = async () => {
    if (!bulkConfirm) return;
    setActionLoading(true);
    try {
      const res = await fetch(`api/dead-letters/${bulkConfirm.action}`, {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ messageIds: bulkConfirm.messageIds }),
      });
      if (!res.ok) {
        const detail = res.status === 400 ? await readError(res) : '';
        throw new Error(detail || `HTTP ${res.status}`);
      }
      const result = await res.json() as BulkDeadLetterResult;
      const succeededSet = new Set(result.succeeded);
      setSelectedIds((prev) => {
        const next = new Set(prev);
        for (const id of succeededSet) next.delete(id);
        return next;
      });
      const verb = bulkConfirm.action === 'requeue' ? 'requeued' : 'discarded';
      if (result.failed.length === 0) {
        setAllPendingTotal(null);
        setToast({
          message: `${result.succeeded.length} ${result.succeeded.length === 1 ? 'message' : 'messages'} ${verb} successfully`,
          severity: 'success',
        });
      } else if (result.succeeded.length > 0) {
        setAllPendingTotal(null);
        setToast({
          message: `${result.succeeded.length} ${verb}, ${result.failed.length} failed (${result.failed[0].error})`,
          severity: 'warning',
        });
      } else {
        setToast({
          message: `Failed to ${bulkConfirm.action} ${result.failed.length} ${result.failed.length === 1 ? 'message' : 'messages'}: ${result.failed[0].error}`,
          severity: 'error',
        });
      }
      setBulkConfirm(null);
      await refresh();
    } catch (e) {
      setToast({ message: e instanceof Error ? e.message : 'Action failed', severity: 'error' });
    } finally {
      setActionLoading(false);
    }
  };

  const selectAllTooltip = !canSubmit
    ? 'You do not have permission to modify dead letters'
    : pendingItems.length === 0
      ? 'No pending messages on this page'
      : allPagePendingSelected
        ? 'Deselect all on this page'
        : 'Select all pending on this page';

  return (
    <Box>
      <PageHeader
        title="Dead Letters"
        filterValue={filter}
        filterOptions={STATUSES}
        onFilterChange={(f) => { setFilter(f); setPage(1); clearSelection(); }}
        loading={loading}
        onRefresh={refresh}
        totalCount={total}
      />

      {error && <Alert severity="error" sx={{ mb: 2 }}>{error}</Alert>}

      <Card>
        {selectedIds.size > 0 && (
          <Toolbar
            variant="dense"
            sx={{
              px: 2,
              py: 1,
              gap: 1.5,
              flexWrap: 'wrap',
              bgcolor: (theme) => alpha(theme.palette.primary.main, 0.08),
              borderBottom: '1px solid',
              borderColor: 'divider',
            }}
          >
            <Typography variant="subtitle2" sx={{ fontWeight: 600 }}>
              {selectedIds.size} {selectedIds.size === 1 ? 'message' : 'messages'} selected
            </Typography>
            {allPendingTotal !== null && allPendingTotal > selectedIds.size && (
              <Typography variant="body2" color="text.secondary">
                (first {selectedIds.size} of {allPendingTotal} pending)
              </Typography>
            )}
            {showSelectAllPending && (
              <Button
                size="small"
                onClick={handleSelectAllPending}
                disabled={selectingAllPending}
                startIcon={selectingAllPending ? <CircularProgress size={14} /> : undefined}
              >
                {filter === 'Pending' ? `Select all ${total} pending` : 'Select all pending'}
              </Button>
            )}
            <Box sx={{ flexGrow: 1 }} />
            <Button
              size="small"
              variant="contained"
              startIcon={<ReplayIcon fontSize="small" />}
              disabled={!canSubmit || actionLoading}
              onClick={() => openBulkAction('requeue')}
            >
              Requeue
            </Button>
            <Button
              size="small"
              variant="outlined"
              color="error"
              startIcon={<DeleteOutlineIcon fontSize="small" />}
              disabled={!canSubmit || actionLoading}
              onClick={() => openBulkAction('discard')}
            >
              Discard
            </Button>
            <Button size="small" color="inherit" disabled={actionLoading} onClick={clearSelection}>
              Clear
            </Button>
          </Toolbar>
        )}

        {loading && !data ? (
          <Box sx={{ display: 'flex', justifyContent: 'center', p: 6 }}><CircularProgress /></Box>
        ) : (
          <TableContainer>
            <Table size="small">
              <TableHead>
                <TableRow>
                  <TableCell padding="checkbox">
                    <Tooltip title={selectAllTooltip}>
                      <span style={{ display: 'inline-flex' }}>
                        <Checkbox
                          size="small"
                          sx={{ p: 0 }}
                          indeterminate={somePagePendingSelected}
                          checked={allPagePendingSelected}
                          disabled={pendingItems.length === 0 || !canSubmit}
                          onChange={toggleSelectPage}
                          slotProps={{ input: { 'aria-label': 'Select all pending dead letters on this page' } }}
                        />
                      </span>
                    </Tooltip>
                  </TableCell>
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
                    <TableCell colSpan={8} align="center" sx={{ py: 4, color: 'text.secondary' }}>
                      {data === null ? 'Dead letter tracking is not configured' : 'No dead letters found'}
                    </TableCell>
                  </TableRow>
                )}
                {items.map((dl) => {
                  const isPending = dl.status === 'Pending';
                  const isSelected = selectedIds.has(dl.messageId);
                  return (
                    <TableRow key={dl.messageId} hover selected={isSelected}>
                      <TableCell padding="checkbox">
                        {isPending ? (
                          <Checkbox
                            size="small"
                            sx={{ p: 0 }}
                            checked={isSelected}
                            disabled={!canSubmit}
                            onClick={(e) => {
                              e.stopPropagation();
                              toggleSelectOne(dl.messageId, e.shiftKey);
                            }}
                            onChange={() => {}}
                            slotProps={{ input: { 'aria-label': `Select dead letter ${dl.messageId}` } }}
                          />
                        ) : (
                          <Tooltip title="Only pending messages can be selected">
                            <span style={{ display: 'inline-flex' }}>
                              <Checkbox size="small" sx={{ p: 0 }} checked={false} disabled />
                            </span>
                          </Tooltip>
                        )}
                      </TableCell>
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
                          {isPending && (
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
                  );
                })}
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

      <Dialog open={!!bulkConfirm} onClose={() => !actionLoading && setBulkConfirm(null)} maxWidth="sm">
        <DialogTitle>
          {bulkConfirm?.action === 'requeue'
            ? `Requeue ${bulkConfirm.messageIds.length} ${bulkConfirm.messageIds.length === 1 ? 'message' : 'messages'}?`
            : `Discard ${bulkConfirm?.messageIds.length ?? 0} ${bulkConfirm?.messageIds.length === 1 ? 'message' : 'messages'}?`}
        </DialogTitle>
        <DialogContent>
          <DialogContentText>
            {bulkConfirm?.action === 'requeue'
              ? `The ${bulkConfirm.messageIds.length} selected ${bulkConfirm.messageIds.length === 1 ? 'message' : 'messages'} will be sent back to their original queues for processing with their stored bodies.`
              : `The ${bulkConfirm?.messageIds.length ?? 0} selected ${bulkConfirm?.messageIds.length === 1 ? 'message' : 'messages'} will be permanently deleted.`}
          </DialogContentText>
        </DialogContent>
        <DialogActions>
          <Button onClick={() => setBulkConfirm(null)} disabled={actionLoading}>Cancel</Button>
          <Button
            onClick={handleBulkConfirm}
            color={bulkConfirm?.action === 'discard' ? 'error' : 'primary'}
            variant="contained"
            disabled={actionLoading}
            startIcon={actionLoading ? <CircularProgress size={16} color="inherit" /> : undefined}
          >
            {bulkConfirm?.action === 'requeue' ? `Requeue (${bulkConfirm.messageIds.length})` : `Discard (${bulkConfirm?.messageIds.length ?? 0})`}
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
