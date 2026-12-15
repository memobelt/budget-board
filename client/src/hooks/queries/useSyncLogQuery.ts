import { useQuery } from "@tanstack/react-query";
import { AxiosResponse } from "axios";
import { syncLogsQueryKey } from "~/helpers/requests";
import { ISyncLogDetailsResponse } from "~/models/syncLog";
import { useAuth } from "~/providers/AuthProvider/AuthProvider";

export const useSyncLogQuery = (syncLogId: string) => {
  const { request } = useAuth();

  return useQuery({
    queryKey: [syncLogsQueryKey, syncLogId],
    queryFn: async (): Promise<ISyncLogDetailsResponse> => {
      const res: AxiosResponse = await request({
        url: `/api/syncLog/${encodeURIComponent(syncLogId)}`,
        method: "GET",
      });

      return res.data as ISyncLogDetailsResponse;
    },
  });
};
