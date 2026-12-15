import { Group, Skeleton, Stack } from "@mantine/core";
import { BodyText, HeadingText, Pagination } from "@teelur/budget-board-ui";
import { InfoIcon } from "lucide-react";
import React from "react";
import { useTranslation } from "react-i18next";
import { useSyncLogsQuery } from "~/hooks/queries/useSyncLogsQuery";
import LogCard from "./LogCard/LogCard";

const LOGS_PER_PAGE = 20;

const Logs = (): React.ReactNode => {
  const { t } = useTranslation();
  const syncLogsQuery = useSyncLogsQuery();
  const [page, setPage] = React.useState(1);

  const logs = syncLogsQuery.data ?? [];
  const totalPages = Math.max(1, Math.ceil(logs.length / LOGS_PER_PAGE));
  const activePage = Math.min(page, totalPages);

  const getContent = () => {
    if (syncLogsQuery.isPending) {
      return <Skeleton h={300} w="100%" radius="lg" />;
    }

    // The error itself is shown as a notification.
    if (syncLogsQuery.isError) {
      return null;
    }

    if (logs.length === 0) {
      return (
        <Group justify="center" align="center" gap="0.5rem">
          <InfoIcon size={20} color="var(--bbui-color-text-muted)" />
          <BodyText tone="muted" size="sm">
            {t("no_logs")}
          </BodyText>
        </Group>
      );
    }

    return (
      <>
        <Stack gap="0.5rem">
          {logs
            .slice((activePage - 1) * LOGS_PER_PAGE, activePage * LOGS_PER_PAGE)
            .map((log) => (
              <LogCard key={log.id} log={log} />
            ))}
        </Stack>
        {totalPages > 1 && (
          <Group justify="center">
            <Pagination
              size="sm"
              value={activePage}
              onChange={setPage}
              total={totalPages}
            />
          </Group>
        )}
      </>
    );
  };

  return (
    <Stack w="100%" maw={1400} gap="0.75rem">
      <Stack gap={0}>
        <HeadingText level={5} tone="heading">
          {t("logs")}
        </HeadingText>
        <BodyText tone="secondary" size="sm">
          {t("logs_description")}
        </BodyText>
      </Stack>
      {getContent()}
    </Stack>
  );
};

export default Logs;
