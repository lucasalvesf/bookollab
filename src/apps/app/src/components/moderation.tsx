import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { Ban, Flag, Check, EyeOff, MessageSquareOff, Undo2, X, Volume2, type LucideIcon } from 'lucide-react-native';
import { useState } from 'react';
import { Text, View } from 'react-native';

import { api } from '@/api/client';
import { unwrap } from '@/api/hooks';
import type { components } from '@/api/schema';
import { Avatar } from '@/components/avatar';
import { Empty, Loadable, Row, Section, Tag, type TagTone } from '@/components/layout';
import { useMenu, type MenuAction, type MenuItem } from '@/components/menu';
import { ChipPicker } from '@/components/pickers';
import { Button, Notice } from '@/components/ui';
import { makeStyles } from '@/theme';

type TargetKind = components['schemas']['ReportTargetKind'];
type Report = components['schemas']['ReportDto'];
type Rating = components['schemas']['ContentRating'];

const REASONS = ['Conteúdo ofensivo ou assédio', 'Spam ou propaganda', 'Conteúdo impróprio para a classificação', 'Violação das regras da comunidade', 'Outro motivo'];
const MUTES: { label: string; minutes: number }[] = [
  { label: '1 hora', minutes: 60 },
  { label: '1 dia', minutes: 60 * 24 },
  { label: '7 dias', minutes: 60 * 24 * 7 },
  { label: '30 dias', minutes: 60 * 24 * 30 },
];
const KIND_LABEL: Record<TargetKind, string> = { Chapter: 'Post', SceneAction: 'Mensagem', Character: 'Personagem', Sheet: 'Ficha', Member: 'Membro' };
const LOG_LABEL: Record<components['schemas']['ModerationActionKind'], { text: string; tone: TagTone }> = {
  Mute: { text: 'Silenciou', tone: 'warning' },
  Unmute: { text: 'Liberou', tone: 'success' },
  Kick: { text: 'Expulsou', tone: 'danger' },
  Ban: { text: 'Baniu', tone: 'danger' },
  Unban: { text: 'Desbaniu', tone: 'success' },
  ReportResolved: { text: 'Resolveu denúncia', tone: 'brand' },
  ReportDismissed: { text: 'Ignorou denúncia', tone: 'neutral' },
  ContentRemoved: { text: 'Removeu conteúdo', tone: 'danger' },
  RatingChanged: { text: 'Mudou a classificação', tone: 'warning' },
};

function when(iso: string | null | undefined) {
  return iso ? new Date(iso).toLocaleString('pt-BR', { day: '2-digit', month: '2-digit', hour: '2-digit', minute: '2-digit' }) : '';
}

/** Menu entries to report content and to sanction members, built on the app's menus (no extra modals). */
export function useModeration(slug: string) {
  const { openMenu, toast } = useMenu();
  const queryClient = useQueryClient();

  const fail = (error: unknown, fallback: string) => toast((error as { detail?: string } | undefined)?.detail ?? fallback);
  const refresh = () => {
    for (const key of ['reports', 'sanctions', 'moderation-log', 'members']) queryClient.invalidateQueries({ queryKey: [key, slug] });
  };

  const sendReport = async (targetKind: TargetKind, targetId: string, reason: string) => {
    const { response, error } = await api.POST('/communities/{slug}/reports', { params: { path: { slug } }, body: { targetKind, targetId, reason } });
    if (!response.ok) return fail(error, 'Não foi possível enviar a denúncia.');
    toast('Denúncia enviada à moderação');
  };

  /** "Denunciar" entry: opens the reason picker. */
  const reportItem = (targetKind: TargetKind, targetId: string): MenuAction => ({
    label: 'Denunciar',
    icon: Flag,
    onPress: () =>
      openMenu([...REASONS.map((reason) => ({ label: reason, onPress: () => void sendReport(targetKind, targetId, reason) })), { label: 'Cancelar', icon: X, onPress: () => undefined }], undefined, 'Qual o motivo?'),
  });

  const mute = async (userId: string, name: string, minutes: number) => {
    const { response, error } = await api.POST('/communities/{slug}/members/{userId}/mute', { params: { path: { slug, userId } }, body: { minutes, reason: null } });
    if (!response.ok) return fail(error, 'Não foi possível silenciar.');
    toast(`${name} foi silenciado`);
    refresh();
  };
  const ban = async (userId: string, name: string) => {
    const { response, error } = await api.POST('/communities/{slug}/members/{userId}/ban', { params: { path: { slug, userId } }, body: { reason: null } });
    if (!response.ok) return fail(error, 'Não foi possível banir.');
    toast(`${name} foi banido`);
    refresh();
  };

  /** "Silenciar…" and "Banir…" entries for a member (only shown to who can moderate members). */
  const sanctionItems = (userId: string, name: string, allowed: boolean): MenuItem[] =>
    allowed
      ? [
          'separator',
          { label: 'Silenciar…', icon: MessageSquareOff, onPress: () => openMenu([...MUTES.map((m) => ({ label: m.label, onPress: () => void mute(userId, name, m.minutes) })), { label: 'Cancelar', icon: X, onPress: () => undefined }], undefined, `Silenciar ${name} por quanto tempo?`) },
          { label: 'Banir…', icon: Ban, danger: true, onPress: () => openMenu([{ label: `Banir ${name}`, icon: Ban, danger: true, onPress: () => void ban(userId, name) }, { label: 'Cancelar', icon: X, onPress: () => undefined }], undefined, 'Banir da comunidade? Ele não poderá voltar.') },
        ]
      : [];

  return { reportItem, sanctionItems };
}

/** Moderation queue: open reports, with the actions a moderator can take. */
export function ReportsAdmin({ slug, canSanction }: { slug: string; canSanction: boolean }) {
  const styles = useStyles();
  const queryClient = useQueryClient();
  const [status, setStatus] = useState<'Open' | 'Resolved' | 'Dismissed'>('Open');
  const [error, setError] = useState<string | null>(null);
  const reports = useQuery({
    queryKey: ['reports', slug, status],
    queryFn: () => unwrap(api.GET('/communities/{slug}/reports', { params: { path: { slug }, query: { status } } })),
  });
  const resolve = useMutation({
    mutationFn: (v: { id: string; body: components['schemas']['ResolveReportRequest'] }) =>
      unwrap(api.POST('/communities/{slug}/reports/{id}/resolve', { params: { path: { slug, id: v.id } }, body: v.body })),
    onSuccess: () => {
      setError(null);
      for (const key of ['reports', 'sanctions', 'moderation-log']) queryClient.invalidateQueries({ queryKey: [key, slug] });
    },
    onError: (e) => setError((e as Error).message),
  });

  return (
    <Section title="Denúncias">
      <ChipPicker<'Open' | 'Resolved' | 'Dismissed'>
        segmented
        value={status}
        onChange={setStatus}
        options={[{ value: 'Open', label: 'Abertas' }, { value: 'Resolved', label: 'Resolvidas' }, { value: 'Dismissed', label: 'Ignoradas' }]}
      />
      {error ? <Notice kind="error">{error}</Notice> : null}
      <Loadable query={reports}>
        {(list) =>
          list.length === 0 ? (
            <Empty icon={Flag}>{status === 'Open' ? 'Nenhuma denúncia aberta. Tudo em ordem!' : 'Nada por aqui.'}</Empty>
          ) : (
            list.map((r) => <ReportCard key={r.id} r={r} canSanction={canSanction} busy={resolve.isPending} onResolve={(body) => resolve.mutate({ id: r.id, body })} />)
          )
        }
      </Loadable>
      <Text style={styles.hint}>Denúncias contra membros de cargo igual ou acima do seu só permitem ignorar ou marcar como resolvida.</Text>
    </Section>
  );
}

function ReportCard({ r, canSanction, busy, onResolve }: { r: Report; canSanction: boolean; busy: boolean; onResolve: (body: components['schemas']['ResolveReportRequest']) => void }) {
  const styles = useStyles();
  const { openMenu } = useMenu();
  const canRemove = r.targetKind === 'Chapter' || r.targetKind === 'SceneAction';
  const act = (extra: Partial<components['schemas']['ResolveReportRequest']>) => onResolve({ dismiss: false, note: null, muteMinutes: null, removeContent: false, ban: false, ...extra });
  const open = r.status === 'Open';

  return (
    <View style={styles.card}>
      <View style={styles.cardHead}>
        <Tag label={KIND_LABEL[r.targetKind]} tone="neutral" />
        <Text style={styles.cardTitle} numberOfLines={2}>{r.targetLabel ?? '—'}</Text>
      </View>
      <Text style={styles.reason}>{`“${r.reason}”`}</Text>
      <Text style={styles.meta}>
        {`Denunciado por ${r.reporterName}${r.targetUserName ? ` · contra ${r.targetUserName}` : ''} · ${when(r.createdAt)}`}
      </Text>
      {!open ? (
        <Text style={styles.meta}>{`${r.status === 'Resolved' ? 'Resolvida' : 'Ignorada'} por ${r.handledByName ?? '—'} em ${when(r.handledAt)}${r.resolution ? ` — ${r.resolution}` : ''}`}</Text>
      ) : (
        <View style={styles.actions}>
          <Button title="Ignorar" icon={X} size="sm" variant="ghost" disabled={busy} onPress={() => onResolve({ dismiss: true, note: null, muteMinutes: null, removeContent: false, ban: false })} />
          <Button title="Resolver" icon={Check} size="sm" variant="secondary" disabled={busy} onPress={() => act({})} />
          {canRemove ? <Button title="Remover conteúdo" icon={EyeOff} size="sm" variant="secondary" disabled={busy} onPress={() => act({ removeContent: true })} /> : null}
          {canSanction && r.targetUserId ? (
            <>
              <Button
                title="Silenciar autor"
                icon={MessageSquareOff}
                size="sm"
                variant="secondary"
                disabled={busy}
                onPress={() => openMenu([...MUTES.map((m) => ({ label: m.label, onPress: () => act({ removeContent: canRemove, muteMinutes: m.minutes }) })), { label: 'Cancelar', icon: X, onPress: () => undefined }], undefined, 'Silenciar o autor por quanto tempo?')}
              />
              <Button title="Banir autor" icon={Ban} size="sm" variant="danger" disabled={busy} onPress={() => openMenu([{ label: 'Banir autor e resolver', icon: Ban, danger: true, onPress: () => act({ removeContent: canRemove, ban: true }) }, { label: 'Cancelar', icon: X, onPress: () => undefined }], undefined, 'Banir da comunidade?')} />
            </>
          ) : null}
        </View>
      )}
    </View>
  );
}

/** Muted and banned members, with the button to undo each. */
export function SanctionsAdmin({ slug }: { slug: string }) {
  const queryClient = useQueryClient();
  const sanctions = useQuery({
    queryKey: ['sanctions', slug],
    queryFn: () => unwrap(api.GET('/communities/{slug}/moderation/sanctions', { params: { path: { slug } } })),
  });
  const undo = useMutation({
    mutationFn: (v: { userId: string; ban: boolean }) =>
      unwrap(
        v.ban
          ? api.POST('/communities/{slug}/bans/{userId}/remove', { params: { path: { slug, userId: v.userId } } })
          : api.POST('/communities/{slug}/members/{userId}/unmute', { params: { path: { slug, userId: v.userId } } }),
      ),
    onSuccess: () => {
      for (const key of ['sanctions', 'moderation-log', 'members']) queryClient.invalidateQueries({ queryKey: [key, slug] });
    },
  });

  return (
    <Loadable query={sanctions}>
      {(s) => (
        <>
          <Section title={`Silenciados (${s.muted.length})`} icon={MessageSquareOff}>
            {s.muted.length === 0 ? (
              <Empty icon={Volume2}>Ninguém silenciado.</Empty>
            ) : (
              s.muted.map((m) => (
                <Row
                  key={m.userId}
                  title={m.displayName}
                  subtitle={`@${m.userName} · até ${when(m.until)}${m.reason ? ` · ${m.reason}` : ''}`}
                  left={<Avatar name={m.displayName} imageKey={m.avatarKey} size={40} />}
                  right={<Button title="Liberar" icon={Undo2} size="sm" variant="secondary" onPress={() => undo.mutate({ userId: m.userId, ban: false })} />}
                />
              ))
            )}
          </Section>
          <Section title={`Banidos (${s.banned.length})`} icon={Ban}>
            {s.banned.length === 0 ? (
              <Empty icon={Check}>Ninguém banido.</Empty>
            ) : (
              s.banned.map((m) => (
                <Row
                  key={m.userId}
                  title={m.displayName}
                  subtitle={`@${m.userName} · desde ${when(m.since)}${m.reason ? ` · ${m.reason}` : ''}`}
                  left={<Avatar name={m.displayName} imageKey={m.avatarKey} size={40} />}
                  right={<Button title="Desbanir" icon={Undo2} size="sm" variant="secondary" onPress={() => undo.mutate({ userId: m.userId, ban: true })} />}
                />
              ))
            )}
          </Section>
        </>
      )}
    </Loadable>
  );
}

/** Who did what, to whom, when and why. */
export function ModerationLogAdmin({ slug }: { slug: string }) {
  const log = useQuery({
    queryKey: ['moderation-log', slug],
    queryFn: () => unwrap(api.GET('/communities/{slug}/moderation/log', { params: { path: { slug } } })),
  });
  return (
    <Section title="Registro de moderação">
      <Loadable query={log}>
        {(list) =>
          list.length === 0 ? (
            <Empty>Nenhuma ação registrada ainda.</Empty>
          ) : (
            list.map((e) => (
              <Row
                key={e.id}
                title={`${e.actorName} ${LOG_LABEL[e.kind].text.toLowerCase()}${e.targetName ? ` ${e.targetName}` : ''}`}
                subtitle={`${when(e.createdAt)}${e.expiresAt ? ` · até ${when(e.expiresAt)}` : ''}${e.reason ? ` · ${e.reason}` : ''}`}
                right={<Tag label={LOG_LABEL[e.kind].text} tone={LOG_LABEL[e.kind].tone} />}
              />
            ))
          )
        }
      </Loadable>
    </Section>
  );
}

const RATINGS: { value: Rating; label: string; hint: string }[] = [
  { value: 'Free', label: 'Livre', hint: 'Qualquer pessoa pode entrar.' },
  { value: 'Sixteen', label: '+16', hint: 'Só quem tem 16 anos ou mais (pela data de nascimento do cadastro).' },
  { value: 'Eighteen', label: '+18', hint: 'Só maiores de 18, que também declaram a maioridade ao entrar. Fica oculta para menores no Descobrir.' },
];

/** Content rating of the community (Livre / +16 / +18). Explicit sexual content is forbidden on the whole platform. */
export function RatingAdmin({ slug, current }: { slug: string; current: Rating }) {
  const queryClient = useQueryClient();
  const [value, setValue] = useState<Rating>(current);
  const save = useMutation({
    mutationFn: (rating: Rating) => unwrap(api.PUT('/communities/{slug}/rating', { params: { path: { slug } }, body: { rating } })),
    onSuccess: () => {
      queryClient.invalidateQueries({ queryKey: ['community', slug] });
      queryClient.invalidateQueries({ queryKey: ['moderation-log', slug] });
    },
  });
  return (
    <Section title="Classificação de conteúdo">
      <ChipPicker<Rating>
        segmented
        value={value}
        onChange={(v) => {
          setValue(v);
          save.mutate(v);
        }}
        options={RATINGS.map((r) => ({ value: r.value, label: r.label }))}
      />
      <Notice kind="info">{RATINGS.find((r) => r.value === value)?.hint}</Notice>
      <Notice kind="info">Conteúdo sexual explícito é proibido em toda a plataforma, em qualquer classificação.</Notice>
      {save.isError ? <Notice kind="error">{(save.error as Error).message}</Notice> : null}
    </Section>
  );
}

export type { LucideIcon };

const useStyles = makeStyles((colors) => ({
  card: { gap: 8, padding: 14, borderRadius: 12, borderWidth: 1, borderColor: colors.border, backgroundColor: colors.surface },
  cardHead: { flexDirection: 'row', alignItems: 'center', gap: 8 },
  cardTitle: { flex: 1, fontSize: 15, fontWeight: '600', color: colors.text },
  reason: { fontSize: 14, color: colors.text, lineHeight: 20 },
  meta: { fontSize: 12.5, color: colors.textMuted },
  actions: { flexDirection: 'row', flexWrap: 'wrap', gap: 8, marginTop: 4 },
  hint: { fontSize: 12.5, color: colors.textMuted },
}));
