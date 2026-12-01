import { useCallback, useEffect, useRef, useState } from 'react';
import {
  Alert, Autocomplete, Box, Card, Checkbox, Chip, CircularProgress, FormControl, InputLabel, Link, LinearProgress,
  ListItemText, MenuItem, OutlinedInput, Pagination, Select, Table, TableBody, TableCell, TableContainer, TableHead,
  TableRow, TextField, ToggleButton, ToggleButtonGroup, Tooltip, Typography,
} from '@mui/material';
import { JobStatusChip } from '../components/StatusChip';
import PageHeader from '../components/PageHeader';
import { useAutoRefresh } from '../hooks/useAutoRefresh';
import { useDebouncedValue } from '../hooks/useDebouncedValue';
import { formatDate, duration } from '../lib/formatters';
import type { JobGroupInfo, JobInfo } from '../types';

const PAGE_SIZE = 20;
const STATES = ['Created', 'Started', 'Completed', 'Failed'];
const DEBOUNCE_MS = 400;

type View = 'jobs' | 'groups';

interface Page<T> { items: T[]; total: number; }

const ellipsisSx = { maxWidth: 200, overflow: 'hidden', textOverflow: 'ellipsis', whiteSpace: 'nowrap' } as const;

async function readError(res: Response): Promise<string> {
  const text = (await res.text()).trim();
  try {
    const parsed = JSON.parse(text);
    return typeof parsed === 'string' ? parsed : text;
  } catch {
    return text;
  }
}

async function fetchPage<T>(path: string, params: URLSearchParams): Promise<Page<T> | null> {
  const res = await fetch(`${path}?${params}`);
  if (!res.ok) {
    if (res.status === 404) return null;
    const detail = res.status === 400 ? await readError(res) : '';
    throw new Error(detail || `HTTP ${res.status}`);
  }
  const items = await res.json() as T[];
  const total = Number(res.headers.get('X-Total-Count') ?? items.length);
  return { items, total };
}

function SubmitterFilter({ value, onChange }: { value: string; onChange: (value: string) => void }) {
  const [options, setOptions] = useState<string[]>([]);
  const prefix = useDebouncedValue(value.trim(), DEBOUNCE_MS);

  useEffect(() => {
    let cancelled = false;
    const params = new URLSearchParams({ take: '20' });
    if (prefix) params.set('prefix', prefix);
    fetch(`api/job-submitters?${params}`)
      .then((res) => (res.ok ? res.json() as Promise<string[]> : []))
      .then((submitters) => { if (!cancelled) setOptions(submitters); })
      .catch(() => { if (!cancelled) setOptions([]); });
    return () => { cancelled = true; };
  }, [prefix]);

  return (
    <Autocomplete
      freeSolo
      size="small"
      options={options}
      filterOptions={(o) => o}
      inputValue={value}
      onInputChange={(_, v) => onChange(v)}
      sx={{ minWidth: 200 }}
      renderInput={(params) => <TextField {...params} label="Submitter" />}
    />
  );
}

interface Filters { submittedBy: string; correlationId: string; jobTypeName: string; }

const NO_FILTERS: Filters = { submittedBy: '', correlationId: '', jobTypeName: '' };

const trimFilters = (filters: Filters): Filters => ({
  submittedBy: filters.submittedBy.trim(),
  correlationId: filters.correlationId.trim(),
  jobTypeName: filters.jobTypeName.trim(),
});

const sameFilters = (a: Filters, b: Filters) =>
  a.submittedBy === b.submittedBy && a.correlationId === b.correlationId && a.jobTypeName === b.jobTypeName;

interface ViewResult { view: View; page: Page<JobInfo | JobGroupInfo> | null; }

export default function JobsPage() {
  const [view, setView] = useState<View>('jobs');
  const [inputs, setInputs] = useState<Filters>(NO_FILTERS);
  const [applied, setApplied] = useState<Filters>(NO_FILTERS);
  const [states, setStates] = useState<string[]>([]);
  const [page, setPage] = useState(1);
  const appliedRef = useRef(applied);
  appliedRef.current = applied;

  const applyFilters = useCallback((next: Filters) => {
    if (sameFilters(next, appliedRef.current)) return;
    appliedRef.current = next;
    setApplied(next);
    setPage(1);
  }, []);

  const debouncedInputs = useDebouncedValue(inputs, DEBOUNCE_MS);

  useEffect(() => applyFilters(trimFilters(debouncedInputs)), [debouncedInputs, applyFilters]);

  const typeFilter = (field: keyof Filters, value: string) => setInputs((current) => ({ ...current, [field]: value }));

  const setFiltersNow = (changes: Partial<Filters>) => {
    const next = { ...inputs, ...changes };
    setInputs(next);
    applyFilters(trimFilters(next));
  };

  const changeView = (next: View) => {
    setView(next);
    setPage(1);
  };

  const changeStates = (next: string[]) => {
    setStates(next);
    setPage(1);
  };

  const fetchFn = useCallback(async (): Promise<ViewResult> => {
    const params = new URLSearchParams({ skip: String((page - 1) * PAGE_SIZE), take: String(PAGE_SIZE) });
    if (applied.submittedBy) params.set('submittedBy', applied.submittedBy);
    if (applied.correlationId) params.set('correlationId', applied.correlationId);
    if (applied.jobTypeName) params.set('jobTypeName', applied.jobTypeName);
    states.forEach((s) => params.append('state', s));
    return {
      view,
      page: view === 'jobs' ? await fetchPage<JobInfo>('api/jobs', params) : await fetchPage<JobGroupInfo>('api/job-groups', params),
    };
  }, [view, applied, states, page]);

  const { data, loading, error, refresh } = useAutoRefresh(fetchFn, 5000);

  const current = data?.view === view ? data : null;
  const total = current?.page?.total ?? 0;
  const totalPages = Math.ceil(total / PAGE_SIZE);

  useEffect(() => {
    if (current?.page && totalPages > 0 && page > totalPages) setPage(totalPages);
  }, [current, totalPages, page]);

  const showGroup = (group: JobGroupInfo) => {
    setFiltersNow({ correlationId: group.correlationId, jobTypeName: group.jobTypeName });
    changeView('jobs');
  };

  const jobs = view === 'jobs' ? (current?.page?.items ?? []) as JobInfo[] : [];
  const groups = view === 'groups' ? (current?.page?.items ?? []) as JobGroupInfo[] : [];
  const notConfigured = current !== null && current.page === null;

  return (
    <Box>
      <PageHeader title="Jobs" loading={loading} onRefresh={refresh} totalCount={total}>
        <ToggleButtonGroup size="small" exclusive value={view} onChange={(_, v: View | null) => v && changeView(v)}>
          <ToggleButton value="jobs">Jobs</ToggleButton>
          <ToggleButton value="groups">Groups</ToggleButton>
        </ToggleButtonGroup>
      </PageHeader>

      <Box sx={{ display: 'flex', gap: 2, mb: 2, flexWrap: 'wrap' }}>
        <SubmitterFilter value={inputs.submittedBy} onChange={(v) => typeFilter('submittedBy', v)} />
        <TextField size="small" label="Correlation id" value={inputs.correlationId} onChange={(e) => typeFilter('correlationId', e.target.value)} />
        <TextField size="small" label="Job type" value={inputs.jobTypeName} onChange={(e) => typeFilter('jobTypeName', e.target.value)} />
        <FormControl size="small" sx={{ minWidth: 200 }}>
          <InputLabel>State</InputLabel>
          <Select
            multiple
            value={states}
            onChange={(e) => changeStates(typeof e.target.value === 'string' ? e.target.value.split(',') : e.target.value)}
            input={<OutlinedInput label="State" />}
            renderValue={(selected) => selected.join(', ')}
          >
            {STATES.map((s) => (
              <MenuItem key={s} value={s}>
                <Checkbox size="small" checked={states.includes(s)} />
                <ListItemText primary={s} />
              </MenuItem>
            ))}
          </Select>
        </FormControl>
      </Box>

      {error && <Alert severity="error" sx={{ mb: 2 }}>{error}</Alert>}

      <Card>
        {!current && !error ? (
          <Box sx={{ display: 'flex', justifyContent: 'center', p: 6 }}><CircularProgress /></Box>
        ) : view === 'jobs' ? (
          <TableContainer>
            <Table size="small">
              <TableHead>
                <TableRow>
                  <TableCell>Type</TableCell>
                  <TableCell>Description</TableCell>
                  <TableCell>Status</TableCell>
                  <TableCell>Submitter</TableCell>
                  <TableCell>Correlation id</TableCell>
                  <TableCell>Created</TableCell>
                  <TableCell>Completed</TableCell>
                  <TableCell>Duration</TableCell>
                  <TableCell align="center">Retry</TableCell>
                  <TableCell>Fault</TableCell>
                </TableRow>
              </TableHead>
              <TableBody>
                {jobs.length === 0 && (
                  <TableRow>
                    <TableCell colSpan={10} align="center" sx={{ py: 4, color: 'text.secondary' }}>
                      {notConfigured ? 'Job tracking is not configured' : 'No jobs found'}
                    </TableCell>
                  </TableRow>
                )}
                {jobs.map((job) => (
                  <TableRow key={job.jobIdentifier} hover>
                    <TableCell><Typography variant="body2" sx={{ fontWeight: 500 }}>{job.jobTypeName}</Typography></TableCell>
                    <TableCell>
                      <Typography variant="body2" sx={{ ...ellipsisSx, maxWidth: 260 }}>{job.description}</Typography>
                    </TableCell>
                    <TableCell><JobStatusChip status={job.currentState} /></TableCell>
                    <TableCell>
                      {job.submittedBy ? (
                        <Tooltip title="Show only this submitter's jobs">
                          <Link component="button" variant="body2" sx={ellipsisSx} onClick={() => setFiltersNow({ submittedBy: job.submittedBy ?? '' })}>
                            {job.submittedBy}
                          </Link>
                        </Tooltip>
                      ) : <Typography variant="body2" color="text.disabled">—</Typography>}
                    </TableCell>
                    <TableCell>
                      {job.correlationId ? (
                        <Tooltip title="Show only the jobs of this group">
                          <Link component="button" variant="body2" sx={ellipsisSx} onClick={() => setFiltersNow({ correlationId: job.correlationId ?? '' })}>
                            {job.correlationId}
                          </Link>
                        </Tooltip>
                      ) : <Typography variant="body2" color="text.disabled">—</Typography>}
                    </TableCell>
                    <TableCell><Typography variant="body2" sx={{ whiteSpace: 'nowrap' }}>{formatDate(job.created)}</Typography></TableCell>
                    <TableCell><Typography variant="body2" sx={{ whiteSpace: 'nowrap' }}>{formatDate(job.completed)}</Typography></TableCell>
                    <TableCell><Typography variant="body2" sx={{ whiteSpace: 'nowrap' }}>{duration(job.started, job.completed)}</Typography></TableCell>
                    <TableCell align="center"><Typography variant="body2">{job.retryAttempt}</Typography></TableCell>
                    <TableCell>
                      {job.faultReason ? (
                        <Tooltip title={job.faultReason}>
                          <Typography variant="body2" color="error" sx={{ ...ellipsisSx, cursor: 'help' }}>{job.faultReason}</Typography>
                        </Tooltip>
                      ) : <Typography variant="body2" color="text.disabled">—</Typography>}
                    </TableCell>
                  </TableRow>
                ))}
              </TableBody>
            </Table>
          </TableContainer>
        ) : (
          <TableContainer>
            <Table size="small">
              <TableHead>
                <TableRow>
                  <TableCell>Correlation id</TableCell>
                  <TableCell>Type</TableCell>
                  <TableCell>First created</TableCell>
                  <TableCell sx={{ minWidth: 220 }}>Progress</TableCell>
                  <TableCell>States</TableCell>
                </TableRow>
              </TableHead>
              <TableBody>
                {groups.length === 0 && (
                  <TableRow>
                    <TableCell colSpan={5} align="center" sx={{ py: 4, color: 'text.secondary' }}>
                      {notConfigured ? 'Job tracking is not configured' : 'No job groups found'}
                    </TableCell>
                  </TableRow>
                )}
                {groups.map((group) => {
                  const done = group.completedCount + group.failedCount;
                  const percent = group.totalCount === 0 ? 0 : (done / group.totalCount) * 100;
                  return (
                    <TableRow key={`${group.correlationId}\u0000${group.jobTypeName}`} hover sx={{ cursor: 'pointer' }} onClick={() => showGroup(group)}>
                      <TableCell><Typography variant="body2" sx={{ ...ellipsisSx, fontWeight: 500 }}>{group.correlationId}</Typography></TableCell>
                      <TableCell><Typography variant="body2">{group.jobTypeName}</Typography></TableCell>
                      <TableCell><Typography variant="body2" sx={{ whiteSpace: 'nowrap' }}>{formatDate(group.firstCreated)}</Typography></TableCell>
                      <TableCell>
                        <Box sx={{ display: 'flex', alignItems: 'center', gap: 1 }}>
                          <LinearProgress
                            variant="determinate"
                            value={percent}
                            color={group.failedCount > 0 ? 'error' : 'primary'}
                            sx={{ flexGrow: 1, height: 8, borderRadius: 4 }}
                          />
                          <Typography variant="body2" sx={{ whiteSpace: 'nowrap' }}>{done} of {group.totalCount} done</Typography>
                        </Box>
                      </TableCell>
                      <TableCell>
                        <Box sx={{ display: 'flex', gap: 0.5, flexWrap: 'wrap' }}>
                          {group.createdCount > 0 && <Chip size="small" variant="outlined" label={`${group.createdCount} created`} />}
                          {group.startedCount > 0 && <Chip size="small" variant="outlined" color="info" label={`${group.startedCount} started`} />}
                          {group.completedCount > 0 && <Chip size="small" variant="outlined" color="success" label={`${group.completedCount} completed`} />}
                          {group.failedCount > 0 && <Chip size="small" variant="outlined" color="error" label={`${group.failedCount} failed`} />}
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
    </Box>
  );
}
