import { NotificationType, showNotification } from "~/helpers/notifications";
import { useMutation, useQueryClient } from "@tanstack/react-query";
import { AxiosError } from "axios";
import { syncLogsQueryKey, translateAxiosError } from "~/helpers/requests";
import { useAuth } from "~/providers/AuthProvider/AuthProvider";

export const useDeleteSyncLogMutation = () => {
  const queryClient = useQueryClient();
  const { request } = useAuth();

  return useMutation({
    mutationFn: async (syncLogId: string) =>
      await request({
        url: `/api/syncLog/${encodeURIComponent(syncLogId)}`,
        method: "DELETE",
      }),
    onSuccess: async () => {
      // Only the list: the deleted log can still be on screen, and can't be fetched again.
      await queryClient.invalidateQueries({
        queryKey: [syncLogsQueryKey],
        exact: true,
      });
    },
    onError: (error: AxiosError) =>
      showNotification({
        type: NotificationType.Error,
        message: translateAxiosError(error),
      }),
  });
};
