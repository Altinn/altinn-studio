import '@digdir/designsystemet-css';
import '@digdir/designsystemet-css/theme';
import './app.css';

import { StrictMode } from 'react';
import { createRoot } from 'react-dom/client';

import { Layout } from './components/Layout.tsx';
import { AppPage } from './pages/AppPage.tsx';
import { OverviewPage } from './pages/OverviewPage.tsx';
import { RunPage } from './pages/RunPage.tsx';
import { RunsPage } from './pages/RunsPage.tsx';
import { type Route, useRoute } from './route.ts';

function Page({ route }: { route: Route }) {
  switch (route.page) {
    case 'overview':
      return <OverviewPage />;
    case 'runs':
      return <RunsPage />;
    case 'run':
      return <RunPage key={route.runId} runId={route.runId} />;
    case 'app':
      return <AppPage key={route.appId} appId={route.appId} />;
  }
}

function Lab() {
  const route = useRoute();
  return (
    <Layout route={route}>
      <Page route={route} />
    </Layout>
  );
}

createRoot(document.getElementById('root')!).render(
  <StrictMode>
    <Lab />
  </StrictMode>,
);
