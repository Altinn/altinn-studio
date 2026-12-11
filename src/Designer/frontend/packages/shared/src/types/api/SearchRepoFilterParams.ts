export interface SearchRepoFilterParams {
  uid?: number;
  keyword?: string;
  sortby?: string;
  order?: string;
  page?: number;
  limit?: number;
  excludeNonAppRepos?: boolean;
  includeArchived?: boolean;
}
