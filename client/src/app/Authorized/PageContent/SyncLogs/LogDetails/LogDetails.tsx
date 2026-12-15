import { Group, Skeleton, Stack } from "@mantine/core";
import { ActionIcon, CaptionText, HeadingText } from "@teelur/budget-board-ui";
import { ArrowLeftIcon } from "lucide-react";
import React from "react";
import { useTranslation } from "react-i18next";
import { useNavigate, useParams } from "react-router";
import { useSyncLogQuery } from "~/hooks/queries/useSyncLogQuery";
import { useLocale } from "~/providers/LocaleProvider/LocaleProvider";
import DeleteLogButton from "../DeleteLogButton/DeleteLogButton";
import LogAccountCard from "./LogAccountCard/LogAccountCard";

const LogDetails = (): React.ReactNode => {
  const { t } = useTranslation();
  const { dayjs, longDateFormat } = useLocale();
  const navigate = useNavigate();
  const { logId = "" } = useParams();
  const syncLogQuery = useSyncLogQuery(logId);

  const log = syncLogQuery.data;

  const getContent = () => {
    if (syncLogQuery.isPending) {
      return <Skeleton h={300} w="100%" radius="lg" />;
    }

    // The error itself is shown as a notification.
    if (!log) {
      return null;
    }

    return log.accounts.map((account) => (
      <LogAccountCard
        key={`${account.source}-${account.name}`}
        account={account}
      />
    ));
  };

  return (
    <Stack w="100%" maw={1400} gap="0.75rem">
      <Group gap="0.5rem" wrap="nowrap">
        <ActionIcon
          variant="ghost"
          color="muted"
          size="md"
          aria-label={t("back")}
          onClick={() => navigate("/logs")}
        >
          <ArrowLeftIcon size="1.25rem" />
        </ActionIcon>
        <Stack gap={0} flex="1 1 auto">
          <HeadingText level={5} tone="heading">
            {log ? dayjs(log.date).format(longDateFormat) : t("logs")}
          </HeadingText>
          {log && (
            <CaptionText tone="secondary">
              {[
                t("log_account_count", { count: log.accountCount }),
                t("log_last_synced", {
                  time: dayjs(log.lastEntryAt).format("LT"),
                }),
              ].join(" · ")}
            </CaptionText>
          )}
        </Stack>
        {log && (
          <DeleteLogButton
            log={log}
            onDeleted={() => navigate("/logs", { replace: true })}
          />
        )}
      </Group>
      {getContent()}
    </Stack>
  );
};

export default LogDetails;
