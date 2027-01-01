import { useEffect } from 'react';
import './PageLayout.css';
import { Outlet, useLocation, useMatch, useNavigate } from 'react-router-dom';
import classes from './PageLayout.module.css';
import { appContentWrapperId } from '@designer/testing/testids';
import { PageHeader } from 'app-shared/components/PageHeader/PageHeader';
import { RoutePaths } from 'admin/routes/RoutePaths';
import { useUserQuery } from 'app-shared/hooks/queries';
import { StudioCenter, StudioPageSpinner } from '@designer/components';
import { StudioPageError } from 'app-shared/components';
import { useTranslation } from 'react-i18next';

export const PageLayout = () => {
  const { t } = useTranslation();
  const { pathname } = useLocation();
  const navigate = useNavigate();
  const ownerMatch = useMatch(`/${RoutePaths.Owner}/*`);
  const subPath = ownerMatch?.params['*'] || '';
  const ownerInPath = ownerMatch?.params.owner;
  const { data: currentUser, isPending: isUserPending, isError: isUserError } = useUserQuery();

  useEffect(() => {
    window.scrollTo(0, 0);
  }, [pathname]);

  if (isUserPending) {
    return (
      <StudioCenter>
        <StudioPageSpinner spinnerTitle={t('general.loading')} />
      </StudioCenter>
    );
  }

  if (isUserError) {
    return <StudioPageError />;
  }

  // The platform pages belong to no owner, so the header gets the user's own context there. Otherwise it
  // would take the page's path for an organization and link to it.
  const owner = ownerInPath === RoutePaths.Platform ? currentUser.login : ownerInPath;
  const buildPath = (username: string) => (subPath ? `/${username}/${subPath}` : `/${username}`);

  return (
    <div className={classes.container}>
      <div data-testid={appContentWrapperId} className={classes.appContainer}>
        <PageHeader
          owner={owner}
          onOrgSelect={(org) => navigate(buildPath(org.username))}
          onUserSelect={(user) => navigate(buildPath(user.login))}
        />
        <Outlet />
      </div>
    </div>
  );
};
