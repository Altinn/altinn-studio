import { Alert, Heading, Paragraph, Spinner } from '@digdir/designsystemet-react';
import type { ReactNode } from 'react';

import { type Route, hrefs } from '../route.ts';

const navigation = [
  { href: hrefs.overview, label: 'Oversikt', pages: ['overview', 'app'] },
  { href: hrefs.runs, label: 'Kjøringer', pages: ['runs', 'run'] },
];

export function Layout({ route, children }: { route: Route; children: ReactNode }) {
  return (
    <>
      <header className='lab-header'>
        <div className='lab-header__inner'>
          <Paragraph data-size='lg' className='lab-brand'>
            Altinn Studio · E2E-kontroll
          </Paragraph>
          <nav aria-label='Hovedmeny' className='lab-nav'>
            {navigation.map((item) => (
              <a
                key={item.href}
                href={item.href}
                aria-current={item.pages.includes(route.page) ? 'page' : undefined}
              >
                {item.label}
              </a>
            ))}
          </nav>
        </div>
      </header>
      <main className='lab-main'>{children}</main>
    </>
  );
}

export function PageTitle({
  title,
  subtitle,
  actions,
}: {
  title: string;
  subtitle?: ReactNode;
  actions?: ReactNode;
}) {
  return (
    <div className='lab-title-row'>
      <div className='lab-stack'>
        <Heading level={1} data-size='lg'>
          {title}
        </Heading>
        {subtitle && (
          <Paragraph data-size='md' className='lab-subtle'>
            {subtitle}
          </Paragraph>
        )}
      </div>
      {actions && <div className='lab-row'>{actions}</div>}
    </div>
  );
}

/** What a page shows before its data has come, or when it could not load. */
export function Loading({ error }: { error?: string }) {
  return error ? (
    <Alert data-color='danger'>{error}</Alert>
  ) : (
    <Spinner aria-label='Laster' data-size='lg' />
  );
}

export function Section({
  id,
  title,
  description,
  aside,
  children,
}: {
  id: string;
  title: string;
  description?: string;
  aside?: ReactNode;
  children: ReactNode;
}) {
  return (
    <section aria-labelledby={id} className='lab-section'>
      <div className='lab-row lab-row--spread'>
        <div className='lab-stack'>
          <Heading level={2} data-size='xs' id={id}>
            {title}
          </Heading>
          {description && (
            <Paragraph data-size='sm' className='lab-subtle'>
              {description}
            </Paragraph>
          )}
        </div>
        {aside}
      </div>
      {children}
    </section>
  );
}
