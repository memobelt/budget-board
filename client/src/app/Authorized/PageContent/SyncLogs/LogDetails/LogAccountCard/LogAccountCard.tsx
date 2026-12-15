import { Group, Stack } from "@mantine/core";
import {
  Badge,
  BodyText,
  CaptionText,
  CollapsibleCard,
} from "@teelur/budget-board-ui";
import React from "react";
import { useTranslation } from "react-i18next";
import { getNewEntryCount, isSyncNotable } from "~/helpers/syncLogs";
import { ISyncLogAccount } from "~/models/syncLog";
import LogSync from "./LogSync/LogSync";

interface LogAccountCardProps {
  account: ISyncLogAccount;
}

const LogAccountCard = (props: LogAccountCardProps): React.ReactNode => {
  const { t } = useTranslation();
  const { account } = props;

  const newCount = getNewEntryCount(account.syncs);

  return (
    <CollapsibleCard
      defaultExpanded={account.syncs.some(isSyncNotable)}
      title={
        <Group justify="space-between" gap="0.5rem" w="100%" pr="0.5rem">
          <Stack gap={0}>
            <BodyText tone="primary" size="md" fw={500}>
              {account.name}
            </BodyText>
            <CaptionText tone="secondary">
              {[
                account.source,
                t("log_sync_count", { count: account.syncs.length }),
              ].join(" · ")}
            </CaptionText>
          </Stack>
          {newCount > 0 && (
            <Badge color="success" variant="light" size="sm">
              {t("log_new_count", { count: newCount })}
            </Badge>
          )}
        </Group>
      }
    >
      <Stack gap="0.75rem">
        {account.syncs.map((sync) => (
          <LogSync key={sync.time} sync={sync} />
        ))}
      </Stack>
    </CollapsibleCard>
  );
};

export default LogAccountCard;
