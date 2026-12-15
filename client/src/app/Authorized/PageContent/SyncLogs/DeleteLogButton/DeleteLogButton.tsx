import { useDisclosure } from "@mantine/hooks";
import { ActionIcon, Tooltip } from "@teelur/budget-board-ui";
import { TrashIcon } from "lucide-react";
import React from "react";
import { useTranslation } from "react-i18next";
import { useDeleteSyncLogMutation } from "~/hooks/mutations/syncLogs/useDeleteSyncLogMutation";
import { ISyncLogResponse } from "~/models/syncLog";
import { useLocale } from "~/providers/LocaleProvider/LocaleProvider";
import DeleteLogsModal from "../DeleteLogsModal/DeleteLogsModal";

interface DeleteLogButtonProps {
  log: ISyncLogResponse;
  onDeleted?: () => void;
}

const DeleteLogButton = (props: DeleteLogButtonProps): React.ReactNode => {
  const { t } = useTranslation();
  const { dayjs, longDateFormat } = useLocale();
  const deleteSyncLogMutation = useDeleteSyncLogMutation();
  const [isOpen, { open, close }] = useDisclosure();

  const onConfirm = async () => {
    try {
      await deleteSyncLogMutation.mutateAsync(props.log.id);
    } catch {
      // The error is shown as a notification.
      return;
    }
    close();
    props.onDeleted?.();
  };

  return (
    <>
      <Tooltip label={t("log_delete_title")}>
        <ActionIcon
          variant="ghost"
          color="error"
          size="compact-md"
          aria-label={t("log_delete_title")}
          onClick={open}
        >
          <TrashIcon size="1rem" />
        </ActionIcon>
      </Tooltip>
      <DeleteLogsModal
        isOpen={isOpen}
        onClose={close}
        title={t("log_delete_title")}
        message={t("log_delete_confirm", {
          date: dayjs(props.log.date).format(longDateFormat),
        })}
        isPending={deleteSyncLogMutation.isPending}
        onConfirm={onConfirm}
      />
    </>
  );
};

export default DeleteLogButton;
