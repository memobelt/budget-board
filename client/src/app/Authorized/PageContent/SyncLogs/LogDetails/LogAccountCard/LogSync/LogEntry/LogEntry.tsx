import classes from "../LogSync.module.css";

import { Group } from "@mantine/core";
import { Badge, BodyText, CaptionText } from "@teelur/budget-board-ui";
import React from "react";
import { useTranslation } from "react-i18next";
import { useSensitiveAmountFormatter } from "~/hooks/useSensitiveAmountFormatter";
import { ISyncLogEntry, SyncLogEntryStatuses } from "~/models/syncLog";
import { useLocale } from "~/providers/LocaleProvider/LocaleProvider";

interface LogEntryProps {
  entry: ISyncLogEntry;
}

const LogEntry = (props: LogEntryProps): React.ReactNode => {
  const { t } = useTranslation();
  const { dayjs, dateFormat } = useLocale();
  const formatSensitiveAmount = useSensitiveAmountFormatter();
  const { entry } = props;

  const getStatusBadge = () => {
    switch (entry.status) {
      case SyncLogEntryStatuses.New:
        return (
          <Badge color="success" variant="light" size="xs">
            {t("log_status_new")}
          </Badge>
        );
      case SyncLogEntryStatuses.LinkedToManual:
        return (
          <Badge color="info" variant="light" size="xs">
            {t("log_status_linked")}
          </Badge>
        );
      case SyncLogEntryStatuses.AlreadySynced:
        return (
          <Badge color="muted" variant="light" size="xs">
            {t("log_status_already_synced")}
          </Badge>
        );
      case SyncLogEntryStatuses.Skipped:
        return (
          <Badge color="muted" variant="light" size="xs">
            {t("log_status_skipped")}
          </Badge>
        );
      default:
        return null;
    }
  };

  return (
    <div className={classes.entry}>
      <div className={classes.date}>
        <BodyText tone="secondary" size="sm">
          {entry.date ? dayjs(entry.date).format(dateFormat) : "—"}
        </BodyText>
      </div>
      <div className={classes.description}>
        <Group gap="0.5rem">
          <BodyText tone="primary" size="sm">
            {entry.description}
          </BodyText>
          {getStatusBadge()}
          {entry.pending && (
            <Badge color="warning" variant="light" size="xs">
              {t("pending")}
            </Badge>
          )}
        </Group>
        <CaptionText tone="muted">
          {t("log_entry_id", { id: entry.syncID })}
        </CaptionText>
      </div>
      <div className={classes.amount}>
        <BodyText tone="primary" size="sm" fw={500}>
          {entry.receivedAmount === null
            ? "—"
            : formatSensitiveAmount(entry.receivedAmount)}
        </BodyText>
        {entry.savedAmount !== null &&
          entry.savedAmount !== entry.receivedAmount && (
            <CaptionText tone="muted">
              {t("log_saved_as", {
                amount: formatSensitiveAmount(entry.savedAmount),
              })}
            </CaptionText>
          )}
      </div>
    </div>
  );
};

export default LogEntry;
