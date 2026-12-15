import classes from "./LogSync.module.css";

import { Group, Stack, UnstyledButton } from "@mantine/core";
import { Badge, BodyText, Button } from "@teelur/budget-board-ui";
import { ChevronRightIcon } from "lucide-react";
import React from "react";
import { useTranslation } from "react-i18next";
import {
  getNewEntryCount,
  isSyncLogEntryChange,
  isSyncNotable,
} from "~/helpers/syncLogs";
import { ISyncLogAccountSync } from "~/models/syncLog";
import { useLocale } from "~/providers/LocaleProvider/LocaleProvider";
import LogEntry from "./LogEntry/LogEntry";

interface LogSyncProps {
  sync: ISyncLogAccountSync;
}

const LogSync = (props: LogSyncProps): React.ReactNode => {
  const { t } = useTranslation();
  const { dayjs } = useLocale();
  const [isExpanded, setIsExpanded] = React.useState(isSyncNotable(props.sync));

  // Every sync receives weeks of transactions again, so the ones it didn't change
  // stay out of the way of the ones it did.
  const changes = props.sync.entries.filter(isSyncLogEntryChange);
  const unchanged = props.sync.entries.filter((e) => !isSyncLogEntryChange(e));
  const [showUnchanged, setShowUnchanged] = React.useState(
    changes.length === 0,
  );

  const newCount = getNewEntryCount([props.sync]);
  const visibleEntries = showUnchanged ? [...changes, ...unchanged] : changes;

  return (
    <Stack gap="0.25rem">
      <UnstyledButton
        aria-expanded={isExpanded}
        onClick={() => setIsExpanded((expanded) => !expanded)}
      >
        <Group gap="0.5rem">
          <ChevronRightIcon
            size="1rem"
            color="var(--bbui-color-text-muted)"
            className={`${classes.chevron} ${isExpanded ? classes.chevronOpen : ""}`}
          />
          <BodyText tone="primary" size="sm" fw={600}>
            {dayjs(props.sync.time).format("LT")}
          </BodyText>
          <BodyText tone="secondary" size="sm">
            {[
              t("log_received_count", { count: props.sync.entries.length }),
              t("log_new_count", { count: newCount }),
            ].join(" · ")}
          </BodyText>
          {!props.sync.isComplete && (
            <Badge color="warning" variant="light" size="xs">
              {t("log_incomplete")}
            </Badge>
          )}
        </Group>
      </UnstyledButton>
      {isExpanded && (
        <>
          <div>
            {visibleEntries.map((entry, index) => (
              // A provider can send the same transaction twice, so its ID isn't enough.
              <LogEntry key={`${entry.syncID}-${index}`} entry={entry} />
            ))}
          </div>
          {changes.length > 0 && unchanged.length > 0 && (
            <Group>
              <Button
                variant="ghost"
                color="muted"
                size="compact-xs"
                onClick={() => setShowUnchanged((show) => !show)}
              >
                {showUnchanged
                  ? t("log_hide_unchanged")
                  : t("log_show_unchanged", { count: unchanged.length })}
              </Button>
            </Group>
          )}
        </>
      )}
    </Stack>
  );
};

export default LogSync;
